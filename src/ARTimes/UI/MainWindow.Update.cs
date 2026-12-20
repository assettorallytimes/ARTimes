using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ARTimes.Online;
using ARTimes.Site;

namespace ARTimes.UI;

/// <summary>
/// Updates of ARTimes from its GitHub releases: a newer release shows in the status bar
/// and above the screens; once the player accepts, its exe is downloaded beside this one, checked (size,
/// SHA-256, self-test), put in its place, and ARTimes starts again in it at once. Refused
/// during a rally launched or a capture, before the download and after it: ARTimes never
/// goes on once its exe is replaced, as what it has not loaded yet is read from that file.
/// </summary>
public partial class MainWindow
{
    // at the start, then once a day; and again when the site says this version is too old
    private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan UpdateCheckAgainAfter = TimeSpan.FromMinutes(30);

    private readonly DispatcherTimer _updateTimer = new() { Interval = UpdateCheckEvery };
    private UpdateClient? _updates;
    private ReleaseInfo? _release;
    private DateTimeOffset _updateCheckedAt = DateTimeOffset.MinValue;
    private bool _checkingUpdate;
    private bool _installingUpdate;
    private string? _updatedExe;        // the new exe is in place: what starts after closing

    /// <summary>What closing for an update would cut: a rally launched (or waiting for a
    /// new key) or being launched, a capture, the Live page.</summary>
    private bool UpdateBlocked
        => _launching || _run is { Active: true } or { Done: false, Status.Progress: RunProgress.Halted }
           || _live?.IsCapturing == true;

    private void StartUpdateChecks()
    {
        if (!UpdateClient.IsRelease(Product.Version))
        {
            AppLog.Info("app", $"Update: not looked for, {Product.Version} is a development build");
            return;
        }
        _updates = new UpdateClient(Product.Version);
        _updateTimer.Tick += async (_, _) => await CheckUpdateAsync();
        _updateTimer.Start();
        if (_settings.CheckUpdates) _ = CheckUpdateAsync();
        else AppLog.Info("app", "Update: not looked for, turned off in Settings");
    }

    private void CheckUpdatesChanged()
    {
        AppLog.Info("app", $"Update: looking for updates turned {(_settings.CheckUpdates ? "on" : "off")}");
        if (_settings.CheckUpdates)
        {
            _ = CheckUpdateAsync();
        }
        else if (!_installingUpdate)
        {
            _release = null;
            ShowUpdate();
        }
    }

    /// <summary>Looks again when the site refuses this version, unless it was just done.</summary>
    private void CheckUpdateForTheSite()
    {
        if (_site.State == AccountState.Outdated && DateTimeOffset.UtcNow - _updateCheckedAt > UpdateCheckAgainAfter)
            _ = CheckUpdateAsync();
    }

    private async Task CheckUpdateAsync()
    {
        if (_updates is null || !_settings.CheckUpdates || _checkingUpdate || _installingUpdate || _updatedExe is not null) return;
        _checkingUpdate = true;
        try
        {
            var latest = await _updates.LatestAsync();
            _updateCheckedAt = DateTimeOffset.UtcNow;
            // turned off in Settings while GitHub answered: nothing is offered
            if (latest is null || !_settings.CheckUpdates) return;
            if (!UpdateClient.IsNewer(latest.Version, Product.Version))
            {
                AppLog.Info("app", $"Update: the latest release is {latest.Version}, nothing newer than {Product.Version}");
                return;
            }
            if (_release?.Version != latest.Version)
                AppLog.Info("app", $"Update: ARTimes {latest.Version} is out ({Product.Version} running)");
            _release = latest;
            ShowUpdate();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("app", "Update: looking for one failed", ex);   // the next check tries again
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    /// <summary>A newer release: the pill of the status bar, and the banner above the
    /// screens until Later for that version; the site refusing this one keeps it.</summary>
    private void ShowUpdate()
    {
        if (_release is null || _updatedExe is not null)
        {
            UpdateButton.Visibility = Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }
        bool siteNeedsIt = _site.State == AccountState.Outdated;
        UpdateButton.Visibility = Visibility.Visible;
        UpdateButton.IsEnabled = UpdateOpenBtn.IsEnabled = UpdateLaterBtn.IsEnabled = !_installingUpdate;
        UpdateBanner.Visibility = siteNeedsIt || _settings.UpdateLater != _release.Version
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateLaterBtn.Visibility = siteNeedsIt ? Visibility.Collapsed : Visibility.Visible;
        UpdateBannerTitle.Text = Texts.Get("Update.Banner.Title", _release.Version);
        if (!_installingUpdate)
        {
            UpdateButton.Content = Texts.Get("Update.Available", _release.Version);
            UpdateBannerText.Text = " " + Texts.Get(siteNeedsIt ? "Update.Banner.Outdated" : "Update.Banner.Text");
        }
    }

    /// <summary>The download's progress, in the pill and in the banner.</summary>
    private void ShowUpdateProgress(string text)
    {
        UpdateButton.Content = text;
        UpdateBannerText.Text = " " + text;
    }

    /// <summary>Later, in the banner or the dialog: the banner goes until the next version.</summary>
    private void PutUpdateOff()
    {
        if (_release is null || _settings.UpdateLater == _release.Version) return;
        AppLog.Info("app", $"Update: {_release.Version} put off");
        _settings.UpdateLater = _release.Version;
        _settings.Save();
        ShowUpdate();
    }

    private void UpdateLater_Click(object sender, RoutedEventArgs e) => PutUpdateOff();

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_release is not { } release || _updates is null || _installingUpdate || _updatedExe is not null) return;
        if (UpdateBlocked)
        {
            TellUpdateBlocked(release, "Update.Blocked");
            return;
        }

        UpdateButton.IsEnabled = UpdateOpenBtn.IsEnabled = false;
        IReadOnlyList<VersionNotes> notes;
        try { notes = await _updates.NotesAsync(release, Product.Version, Texts.Current); }
        catch (Exception ex)
        {
            AppLog.Error("update", "Reading the notes", ex);   // the update is offered without them
            notes = [];
        }
        finally { UpdateButton.IsEnabled = UpdateOpenBtn.IsEnabled = true; }
        List<string> paragraphs = [Texts.Get("Update.Text", Product.Version, release.Version)];
        if (notes.Count > 0) paragraphs.Add(Texts.Get("Update.Notes"));
        string? answer = AppDialog.Ask(this, Texts.Get("Update.Title", release.Version), paragraphs,
            [
                new AppDialog.Choice("install", Texts.Get("Update.Install"), Main: true),
                new AppDialog.Choice("later", Texts.Get("Update.Later")),
            ],
            // one version: the title says which; several: each under its number
            [.. notes.Select(version => new AppDialog.ListGroup(
                notes.Count > 1 ? Texts.Get("Update.Version", version.Version) : null, version.Items))]);
        if (answer == "install") await InstallUpdateAsync(release);
        else if (answer == "later") PutUpdateOff();
    }

    private async Task InstallUpdateAsync(ReleaseInfo release)
    {
        if (_updates is null || _installingUpdate) return;
        if (UpdateBlocked)
        {
            TellUpdateBlocked(release, "Update.Blocked");   // it began while the notes were read
            return;
        }
        if (Environment.ProcessPath is not { } exe)
        {
            AppLog.Warn("app", "Update: no path of the running exe");
            ShowUpdateFailure(UpdateFailure.Replace);
            return;
        }

        _installingUpdate = true;
        ShowUpdate();
        string downloaded = UpdateInstaller.NewFile(exe);
        UpdateFailure? failure = null;
        try
        {
            DeleteDownload(downloaded);
            int shown = -1;
            bool downloading = true;   // the last reports come after the download's end
            var progress = new Progress<double>(part =>
            {
                int percent = (int)(Math.Clamp(part, 0, 1) * 100);
                if (!downloading || percent == shown) return;
                shown = percent;
                ShowUpdateProgress(Texts.Get("Update.Downloading", release.Version, percent));
            });
            ShowUpdateProgress(Texts.Get("Update.Downloading", release.Version, 0));
            await _updates.DownloadAsync(release, downloaded, progress);
            downloading = false;
            ShowUpdateProgress(Texts.Get("Update.Checking", release.Version));
            await UpdateInstaller.SelfTestAsync(downloaded, release.Version);
            // ARTimes is closing, or a rally or a capture began during the download
            if (!_closingForRelaunch && !_closeConfirmed && !UpdateBlocked)
            {
                UpdateInstaller.Replace(exe, downloaded);
                _updatedExe = exe;
            }
        }
        catch (UpdateException ex)
        {
            AppLog.Warn("app", $"Update to {release.Version} not installed ({ex.Kind}): {ex.Message}", ex.InnerException);
            failure = ex.Kind;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("app", $"Update to {release.Version} not installed", ex);
            failure = UpdateFailure.Unexpected;
        }
        finally
        {
            if (_updatedExe is null)
            {
                try { DeleteDownload(downloaded); }
                catch (UpdateException) { }   // the next start removes it
            }
            _installingUpdate = false;
            ShowUpdate();
        }

        if (failure is { } kind)
        {
            ShowUpdateFailure(kind);
            return;
        }
        if (_updatedExe is null)
        {
            if (!_closingForRelaunch && !_closeConfirmed) TellUpdateBlocked(release, "Update.BlockedSince");
            return;
        }
        // nothing runs that closing would cut: no question, so the old ARTimes cannot go on
        AppLog.Info("app", $"Update: ARTimes closes to start again in {release.Version}");
        _closeConfirmed = true;
        Close();
    }

    private void TellUpdateBlocked(ReleaseInfo release, string key)
    {
        AppLog.Info("app", $"Update to {release.Version} refused: a rally or a capture runs");
        Tell(Texts.Get("Update.Title", release.Version), Texts.Get(key, release.Version));
    }

    /// <exception cref="UpdateException">A file of a former try is there and stays.</exception>
    private static void DeleteDownload(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateFailure.Folder, $"{file} cannot be removed ({ex.Message})", ex);
        }
    }

    private void ShowUpdateFailure(UpdateFailure kind)
    {
        // named in the one failure that leaves the exe under another name
        string exe = Path.GetFileName(Environment.ProcessPath) ?? UpdateClient.ExeName;
        string? answer = AppDialog.Ask(this, Texts.Get("Update.Failed.Title"),
            [Texts.Get(kind switch
            {
                UpdateFailure.Folder => "Update.Failed.Folder",
                UpdateFailure.Download => "Update.Failed.Download",
                UpdateFailure.Disk => "Update.Failed.Disk",
                UpdateFailure.Checksum => "Update.Failed.Checksum",
                UpdateFailure.SelfTest => "Update.Failed.SelfTest",
                UpdateFailure.Replace => "Update.Failed.Replace",
                UpdateFailure.Lost => "Update.Failed.Lost",
                _ => "Update.Failed.Unexpected",
            }, UpdateInstaller.PreviousFile(exe), exe), Texts.Get("Update.Failed.ByHand")],
            [
                new AppDialog.Choice("page", Texts.Get("Update.Failed.OpenPage"), Main: true),
                new AppDialog.Choice("close", Texts.Get("Update.Failed.Close")),
            ]);
        if (answer == "page" && !Shell.TryOpen(UpdateClient.ReleasesPage.AbsoluteUri))
            AppLog.Warn("app", "Update: the releases page could not be opened");
    }

    /// <summary>The end of closing: the new version starts, and waits for this
    /// instance to be gone (it carries the data folder, as a relaunch does).</summary>
    private void StartUpdated()
    {
        _updateTimer.Stop();
        // no new process while Windows ends the session: the new version opens at the next start
        if (_updatedExe is null || _sessionEnding) return;
        var start = new ProcessStartInfo(_updatedExe) { UseShellExecute = false };
        foreach (string argument in Elevation.UpdatedArguments(DataFolder.Path, _launch.FromUser)) start.ArgumentList.Add(argument);
        try
        {
            Process.Start(start)?.Dispose();
            AppLog.Info("app", $"Update: {_release?.Version} started");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("app", "Update: the new version did not start; it will at the next start of ARTimes", ex);
        }
    }
}
