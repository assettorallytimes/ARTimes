using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACRSaveManager.Services;
using ARTimes.Site;
using Microsoft.Win32;

namespace ARTimes.Rallies;

/// <summary>
/// The Rallies screen: the save's two Rally Weekends and the rallies of the
/// library (a folder of JSON files in the data folder) on the left, the rally
/// picked in an editor that holds every option, offline and online alike, on
/// the right. A rally is saved to the library, or written into one or both of
/// the save's weekends, each laid out as the weekend it replaces.
/// </summary>
public partial class RalliesView : UserControl
{
    private const string OfflineEvent = "DefaultRally";
    private const string OnlineEvent = "DefaultOnlineRally";

    // One instance: System.Text.Json caches its reflection behind these, and a
    // fresh one on every export throws that away (CA1869).
    private static readonly System.Text.Json.JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    /// <summary>A rally in one of the lists on the left.</summary>
    public sealed record RallyItem(string Title, string Detail, string? EventName = null, string? Path = null,
                                   RallyWeekend? Weekend = null, Rally? Rally = null, string? Problem = null);

    /// <summary>A car of the list: <paramref name="Id"/> is what goes into the save.</summary>
    public sealed record CarChoice(string Id, string Name);

    private enum Source { None, Save, Library, New }

    private readonly RalliesSettings _settings = RalliesSettings.Load();
    private readonly GameCatalog _catalog = GameCatalog.Default;
    private readonly Random _random = new();
    private readonly string _library = DataFolder.File("rallies");
    private string? _libraryState;     // the folder as last listed; null to list it again in any case

    private string _savePath = string.Empty;
    private readonly Dictionary<string, RallyWeekend> _saveWeekends = [];   // by event name, none under way
    private bool _saveHasSelection;                                         // the stage selection the single-stage modes read
    private string? _saveCar;                                               // the selection's car
    private bool _rallyUnderWay;                                            // the selection is then the rally's: not written

    private const string UnderWayTip = "Rallies.Save.UnderWayTip";

    // What each control says once nothing stops a write.
    private const string SingleTip = "Rallies.SingleTip";
    private const string CarTip = "Rallies.Save.CarTip";
    private const string WriteCarTip = "Rallies.Save.WriteCarTip";

    private Source _source;
    private string? _sourceEvent;      // Source.Save: the weekend shown
    private string? _sourcePath;       // Source.Library: its file
    private string? _cleanJson;        // the rally as last loaded or saved; null when never saved
    private bool _quiet;               // lists and controls being filled, not changed by the user
    private Func<string> _status = () => Texts.Get("Rallies.Status.Ready");

    public RalliesView()
    {
        InitializeComponent();
        Editor.Changed += RefreshProblems;
        Editor.CalendarStarted += TakeCalendarName;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is not true) return;
            RefreshSave();   // the game may have rewritten the save meanwhile
            ReloadIfChanged();
        };
        Texts.Changed += ShowLanguage;
        RefreshLibrary();
        ShowNothing();
        ShowStatus();

        Backups.Keep = _settings.BackupsKept;

        // the player save used last, else the game's own
        string sav = Pick(_settings.SavePath, SaveKind.PlayerData.FileName);
        if (sav.Length > 0) ShowSavePath(sav);

        // An anti-cheat beside the game refuses every write (AntiCheatGuard): said
        // here, after the save has reported its load, so that it stays on screen.
        if (AntiCheat.Found() is string antiCheat) Status(AntiCheatGuard.Notice(antiCheat));
    }

    // ── Host wiring ───────────────────────────────────────────────────────────

    /// <summary>Keeps the settings of the screen, as ARTimes closes.</summary>
    private void Help_Click(object sender, RoutedEventArgs e)
        => ARTimes.Help.HelpLink.Open(ARTimes.Help.HelpView.Rallies);

    /// <summary>The player save this screen works on; empty when none was found.</summary>
    public string SavePath => _savePath;

    /// <summary>The library is listed again: a rally was added from elsewhere (Home).</summary>
    public void Reload() => RefreshLibrary();

    /// <summary>The user is back on this screen: rally files may have been put in the
    /// folder, or taken away, by hand. The rally shown stays as it is.</summary>
    public void ReloadIfChanged()
    {
        if (_libraryState is null || FolderState.Of(_library, "*" + RallyLibrary.Extension) != _libraryState) RefreshLibrary();
    }

    /// <summary>
    /// Opens the creation page of assettorallytimes.com with the rally shown: the
    /// site reads it from the link (contract §7) and the organiser goes on there.
    /// A rally with problems, or too long for a link, stays here.
    /// </summary>
    private void CreateOnSite_Click(object sender, RoutedEventArgs e)
    {
        string title = Texts.Get("Rallies.CreateOnSite");
        if (_source == Source.None)
        {
            Dialogs.Info(Texts.Get("Rallies.CreateOnSite.Nothing"), title);
            return;
        }
        string name = TxtName.Text.Trim();
        var rally = Editor.Read(name, out var problems);
        if (name.Length == 0) problems.Insert(0, Texts.Get("Rallies.Problem.NoName"));
        if (problems.Count > 0)
        {
            Dialogs.Warn(Texts.Get("Rallies.CreateOnSite.Problems", string.Join("\n• ", problems.Distinct())), title);
            return;
        }
        string? link = CreateLink.Build(SiteAddress.Configured, RallyFile.ToJson(rally, _catalog), _catalog);
        if (link is null)
        {
            Dialogs.Warn(Texts.Get("Rallies.CreateOnSite.TooBig"), title);
            return;
        }
        try
        {
            Shell.Open(link);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Dialogs.Error(Texts.Get("Rallies.CreateOnSite.NoBrowser", ex.Message), title);
        }
    }

    public void Shutdown()
    {
        _settings.SavePath = _savePath;
        _settings.Save();
    }

    /// <summary>Remembered path if it still exists, else the game's default save.</summary>
    private static string Pick(string remembered, string defaultName)
    {
        if (remembered.Length > 0 && File.Exists(remembered)) return remembered;
        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "acr", "Saved", "SaveGames", defaultName);
        return File.Exists(fallback) ? fallback : "";
    }

    /// <summary>Shows the save to work on, picked at startup or here.</summary>
    private void ShowSavePath(string path)
    {
        _savePath = path;
        TxtSavePath.Text = path;
        LoadSaveVersion();
        RefreshSave();
        if (_source == Source.None && ListSave.Items.OfType<RallyItem>().FirstOrDefault(i => i.Weekend is not null) is { } first)
            ListSave.SelectedItem = first;
    }

    /// <summary>The status line: a text that follows the language.</summary>
    private void Status(Func<string> text)
    {
        AppLog.Info("rallies", text());
        _status = text;
        ShowStatus();
    }

    private void Status(string key, params object?[] args) => Status(() => Texts.Get(key, args));

    private void ShowStatus() => TxtStatus.Text = _status();

    /// <summary>The texts this code wrote, again in the language just picked.</summary>
    private void ShowLanguage()
    {
        RefreshSave();
        RefreshLibrary();
        ShowSource();
        RefreshProblems();
        ShowStatus();
    }

    /// <summary>A tooltip from the texts, which follows the language; none for a null key.</summary>
    private static void Tip(FrameworkElement control, string? key)
    {
        if (key is null) control.ClearValue(ToolTipProperty);
        else control.SetResourceReference(ToolTipProperty, key);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The save
    // ══════════════════════════════════════════════════════════════════════════

    private void BtnBrowseSave_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Texts.Get("Rallies.Save.BrowseTitle"),
            Filter = Texts.Get("Rallies.Save.BrowseFilter"),
            InitialDirectory = !string.IsNullOrEmpty(_savePath) && File.Exists(_savePath)
                                   ? Path.GetDirectoryName(_savePath)!
                                   : string.Empty,
        };
        if (dlg.ShowDialog() != true) return;

        ShowSavePath(dlg.FileName);
        Status("Rallies.Save.Selected", Path.GetFileName(_savePath));
    }

    private void BtnOpenSaveDir_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_savePath) && File.Exists(_savePath))
            Shell.TryOpen(Path.GetDirectoryName(_savePath)!);
    }

    private void BtnBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateSaveFile()) return;
        try { Status(Backups.Made(Backups.Take(_savePath, File.ReadAllBytes(_savePath)))); }
        catch (Exception ex) { Dialogs.Error(ex.Message, Texts.Get("Rallies.Save.BackupError")); }
    }

    private void BtnRestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateSaveFile()) return;
        try
        {
            var done = Backups.Restore(_savePath, SaveKind.PlayerData);
            if (done is null) return;
            LoadSaveVersion();
            RefreshSave();
            Status(done);
        }
        catch (Exception ex) { Dialogs.Error(ex.Message, Texts.Get("Rallies.Save.RestoreError")); }
    }

    private void BtnExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateSaveFile()) return;
        try
        {
            byte[] data = File.ReadAllBytes(_savePath);
            var json = PlayerSaveJson.Export(data, _savePath);
            var dlg = new SaveFileDialog
            {
                Title = Texts.Get("Rallies.Save.ExportTitle"),
                Filter = Texts.Get("Rallies.Save.ExportFilter"),
                FileName = $"{Path.GetFileNameWithoutExtension(_savePath)}_{DateTime.Now:yyyyMMdd_HHmmss}.json",
                InitialDirectory = Path.GetDirectoryName(_savePath)!,
            };
            if (dlg.ShowDialog() != true) return;

            File.WriteAllText(dlg.FileName, json.ToJsonString(IndentedJson), System.Text.Encoding.UTF8);
            Status("Rallies.Save.Exported", Path.GetFileName(dlg.FileName), data.Length);
        }
        catch (Exception ex) { Dialogs.Error(ex.Message, Texts.Get("Rallies.Save.ExportError")); }
    }

    private void LoadSaveVersion()
    {
        TxtSaveVersion.Text = "";
        if (string.IsNullOrEmpty(_savePath) || !File.Exists(_savePath)) return;
        try { TxtSaveVersion.Text = $"UE {GvasHeader.ReadInfo(File.ReadAllBytes(_savePath)).EngineVersion}"; }
        catch { /* unreadable header: leave the badge empty rather than guess */ }
    }

    /// <summary>
    /// The save's two Rally Weekends in the list, and the weekends a rally can
    /// be written into: those the save holds, with no rally under way.
    /// </summary>
    private void RefreshSave()
    {
        _saveWeekends.Clear();
        _saveHasSelection = false;
        _saveCar = null;
        _rallyUnderWay = false;
        IReadOnlyList<string> recordedCars = [];
        var items = new List<RallyItem>();
        string? problem = null;
        var inProgress = new HashSet<string>();
        var found = new Dictionary<string, RallyWeekend>();
        var unreadable = new Dictionary<string, string>();   // by event name, why its weekend does not read

        if (!string.IsNullOrEmpty(_savePath) && File.Exists(_savePath))
        {
            try
            {
                byte[] data = File.ReadAllBytes(_savePath);
                var list = EventList.Find(data);
                _saveHasSelection = list.Selection is not null;
                _saveCar = list.Selection?.Car;
                _rallyUnderWay = list.RallyInProgress;
                recordedCars = CarSelection.Recorded(data);
                foreach (var ev in list.Events)
                {
                    RallyWeekend? weekend;
                    try { weekend = RallyWeekend.Find(data, ev.Start); }
                    catch (InvalidDataException ex)
                    {
                        unreadable[ev.Name] = ex.Message;
                        continue;
                    }
                    if (weekend is null) continue;
                    found[ev.Name] = weekend;
                    if (ev.RallyInProgress) inProgress.Add(ev.Name);
                    else _saveWeekends[ev.Name] = weekend;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                problem = ex.Message;
            }
        }
        else
        {
            problem = Texts.Get("Rallies.Save.NonePicked");
        }

        foreach (var (name, title) in new[] { (OfflineEvent, Texts.Get("Rallies.Offline")), (OnlineEvent, Texts.Get("Rallies.Online")) })
        {
            if (found.TryGetValue(name, out var weekend))
            {
                string detail = Describe(weekend.Calendar, weekend.IsCustom, weekend.Stages);
                if (inProgress.Contains(name)) detail = Texts.Get("Rallies.Weekend.UnderWay", detail);
                items.Add(new RallyItem(title, detail, name, Weekend: weekend));
            }
            else if (unreadable.TryGetValue(name, out string? why))
            {
                items.Add(new RallyItem(title, Texts.Get("Rallies.Weekend.Unreadable"), name, Problem: why));
            }
            else
            {
                items.Add(new RallyItem(title, problem ?? Texts.Get("Rallies.Weekend.NotSetUp"), name,
                                        Problem: problem ?? Texts.Get("Rallies.Weekend.SetUpFirst")));
            }
        }

        _quiet = true;
        ListSave.ItemsSource = items;
        ListSave.SelectedItem = _source == Source.Save ? items.FirstOrDefault(i => i.EventName == _sourceEvent) : null;
        _quiet = false;

        foreach (var (box, name) in new[] { (ChkOffline, OfflineEvent), (ChkOnline, OnlineEvent) })
        {
            bool can = _saveWeekends.ContainsKey(name);
            box.IsEnabled = can;
            if (!can) box.IsChecked = false;
            Tip(box, can ? null
                : inProgress.Contains(name) ? "Rallies.Weekend.UnderWayTip"
                : unreadable.ContainsKey(name) ? "Rallies.Weekend.UnreadableTip"
                : "Rallies.Weekend.MissingTip");
        }
        ChkSingle.IsEnabled = _saveHasSelection && !_rallyUnderWay;
        if (!ChkSingle.IsEnabled) ChkSingle.IsChecked = false;
        Tip(ChkSingle, _rallyUnderWay ? UnderWayTip : SingleTip);
        FillCars(recordedCars);
    }

    /// <summary>
    /// The game's cars, by the catalog's names, the selection's own picked. A
    /// car the save names is written as the save spells it, the others under
    /// the catalog's id; a car the catalog does not know yet is listed under
    /// the save's id.
    /// </summary>
    private void FillCars(IReadOnlyList<string> recorded)
    {
        string[] known = [.. recorded, .. _saveCar is null ? [] : new[] { _saveCar }];
        var cars = _catalog.Cars
            .Select(c => new CarChoice(known.FirstOrDefault(k => _catalog.Car(k) == c) ?? c.Id, c.Name))
            .Concat(known.Where(k => _catalog.Car(k) is null).Distinct().Select(k => new CarChoice(k, k)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        CmbCar.ItemsSource = cars;
        CmbCar.SelectedItem = _saveCar is null ? null : cars.FirstOrDefault(c => c.Id == _saveCar);
        // with a rally under way the car shows, and stays the rally's
        bool can = _saveCar is not null && !_rallyUnderWay;
        CmbCar.IsEnabled = can;
        BtnWriteCar.IsEnabled = can;
        Tip(CmbCar, _rallyUnderWay ? UnderWayTip : CarTip);
        Tip(BtnWriteCar, _rallyUnderWay ? UnderWayTip : WriteCarTip);
    }

    private void BtnWriteCar_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateSaveFile() || CmbCar.SelectedItem is not CarChoice car) return;
        if (car.Id == _saveCar)
        {
            Dialogs.Info(Texts.Get("Rallies.Car.Same", car.Name), Texts.Get("Rallies.Car.SameTitle"));
            return;
        }
        if (!GameClosed() || !AntiCheatGuard.Allows()) return;

        try
        {
            byte[] original = File.ReadAllBytes(_savePath);
            var write = CarSelection.Replace(original, car.Id);
            string was = _catalog.Car(write.OldCar)?.Name ?? write.OldCar;
            string summary = Texts.Get("Rallies.Car.Summary", car.Name, _savePath, was,
                                       write.OldSizeField, write.NewSizeField);
            if (!Dialogs.Confirm(summary, Texts.Get("Rallies.Write.ConfirmTitle")) || !StillAsRead(original)) return;
            if (!Dialogs.Verified(() => CarSelection.Verify(original, write))) return;

            Status("Rallies.Write.BackupCreated", Path.GetFileName(Backups.Write(_savePath, original)));
            AtomicFile.Write(_savePath, write.Data);
            Backups.KeepWritten(_savePath, write.Data);
            RefreshSave();
            Status("Rallies.Car.Written", car.Name);
        }
        catch (InvalidDataException ex)
        {
            Dialogs.Error(Texts.Get("Rallies.Write.NothingWritten", ex.Message), Texts.Get("Rallies.Write.Refused"));
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message, Texts.Get("Rallies.Write.Error"));
        }
    }

    /// <summary>
    /// False, once the player is told, when the save changed on disk since
    /// <paramref name="original"/> was read (the game started meanwhile), or
    /// the game now runs: a write would lose what it wrote.
    /// </summary>
    private bool StillAsRead(byte[] original)
    {
        if (!GameClosed()) return false;
        if (File.ReadAllBytes(_savePath).AsSpan().SequenceEqual(original)) return true;
        Dialogs.Warn(Texts.Get("Rallies.Write.SaveChanged"), Texts.Get("Rallies.Write.SaveChangedTitle"));
        RefreshSave();
        return false;
    }

    /// <summary>False, once the player is told, while the game runs: it would overwrite the save.</summary>
    internal static bool GameClosed()
    {
        if (!GameInstall.IsRunning()) return true;
        Dialogs.Warn(Texts.Get("Rallies.Write.GameRunning"), Texts.Get("Rallies.Write.GameRunningTitle"));
        return false;
    }

    /// <summary>
    /// "Rally Sweden - 3 days · 9 stages", in the words of the game's menus. The
    /// days are told apart only when the calendar's name does not tell them
    /// already: "Rally Sweden - 3 days, changed · 2 days · 5 stages".
    /// </summary>
    private string Describe(string calendar, bool changed, IReadOnlyList<RallyWeekendStage> stages)
    {
        int days = stages.Count == 0 ? 0 : stages.Max(s => s.Day) + 1;
        string name = Texts.Catalog.Calendar(calendar) ?? calendar;
        string lasts = RallyEditor.Plural("Rallies.Days", days);
        // a calendar the catalog names in English only
        string lastsInCatalog = $"{days} day{(days == 1 ? "" : "s")}";
        bool told = name.EndsWith(lasts, StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(lastsInCatalog, StringComparison.OrdinalIgnoreCase);
        return $"{(changed ? Texts.Get("Rallies.Changed", name) : name)} · " +
               (told ? "" : $"{lasts} · ") +
               RallyEditor.Plural("Rallies.Stages", stages.Count);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The library
    // ══════════════════════════════════════════════════════════════════════════

    private void RefreshLibrary()
    {
        IReadOnlyList<RallyLibrary.Entry> entries;
        string empty = Texts.Get("Rallies.Library.Empty");
        // before the files are read: a change meanwhile shows the next time
        _libraryState = FolderState.Of(_library, "*" + RallyLibrary.Extension);
        try { entries = RallyLibrary.List(_library, _catalog); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the folder itself does not read: the rest of the screen still works
            entries = [];
            empty = Texts.Get("Rallies.Library.Unreadable", ex.Message);
        }
        var items = entries.Select(e => e.Rally is { } rally
            ? new RallyItem(rally.Name, Describe(rally.Weekend.Calendar, !RallyWeekendEdit.IsGameCalendar(rally.Weekend, _catalog),
                                                 rally.Weekend.Stages), Path: e.Path, Rally: rally)
            : new RallyItem(e.Name, Texts.Get("Rallies.Library.UnreadableFile"), Path: e.Path, Problem: e.Error)).ToList();
        // a file still being copied, or held by another program, may read the next time; one
        // that opens and is no rally stays so until it changes
        if (entries.Any(e => e.Rally is null && !FolderState.Opens(e.Path))) _libraryState = null;
        TxtLibraryEmpty.Text = empty;

        _quiet = true;
        ListLibrary.ItemsSource = items;
        _quiet = false;
        SelectShownInLibrary();
        TxtLibraryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Selects the rally shown, without loading anything; none when it is not of the library.</summary>
    private void SelectShownInLibrary()
    {
        _quiet = true;
        ListLibrary.SelectedItem = _source == Source.Library
            ? ListLibrary.Items.OfType<RallyItem>().FirstOrDefault(i => SamePath(i.Path, _sourcePath)) : null;
        _quiet = false;
    }

    private static bool SamePath(string? a, string? b) => RallyLibrary.SamePath(a, b);

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeave()) return;
        var rally = Rally.New(RallyLibrary.FreeName(_library, Texts.Get("Rallies.Library.NewName")), _catalog, _random);
        Show(rally, Source.New);
    }

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_source == Source.None) return;
        var rally = Editor.Read(TxtName.Text.Trim(), out _);
        rally = rally with
        {
            Name = RallyLibrary.FreeName(_library, rally.Name.Length == 0 ? Texts.Get("Rallies.Library.DefaultName") : rally.Name),
        };
        Show(rally, Source.New);
        _cleanJson = null;   // a copy to save
        RefreshProblems();
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_source != Source.Library || _sourcePath is null) return;
        if (!Dialogs.Confirm(Texts.Get("Rallies.Library.DeleteConfirm", Path.GetFileName(_sourcePath)),
                             Texts.Get("Rallies.Library.DeleteTitle")))
        {
            return;
        }

        try { RecycleBin.Send(_sourcePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message, Texts.Get("Rallies.Library.DeleteError"));
            return;
        }
        Status("Rallies.Library.Deleted", Path.GetFileName(_sourcePath));
        ShowNothing();
        RefreshLibrary();
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Texts.Get("Rallies.Library.ImportTitle"),
            Filter = Texts.Get("Rallies.Library.ImportFilter"),
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;

        var imported = new List<string>();
        var refused = new List<string>();
        foreach (string file in dlg.FileNames)
        {
            try
            {
                var rally = RallyFile.Parse(File.ReadAllText(file), _catalog);
                rally = rally with { Name = RallyLibrary.FreeName(_library, rally.Name) };
                imported.Add(RallyLibrary.Save(_library, rally, _catalog));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                refused.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        RefreshLibrary();
        if (refused.Count > 0)
            Dialogs.Warn(Texts.Get("Rallies.Library.NotImported", string.Join("\n• ", refused)), Texts.Get("Rallies.Library.ImportDialog"));
        if (imported.Count > 0)
        {
            int count = imported.Count;
            Status(() => Texts.Get(count == 1 ? "Rallies.Library.Imported.One" : "Rallies.Library.Imported.Many", count));
        }
    }

    private void BtnOpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_library);
            Shell.TryOpen(_library);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message, Texts.Get("Rallies.Library"));
        }
    }

    private void BtnSaveLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_source == Source.None) return;
        string name = TxtName.Text.Trim();
        string title = Texts.Get("Rallies.Library.SaveTo");
        if (name.Length == 0)
        {
            Dialogs.Warn(Texts.Get("Rallies.Library.NoName"), Texts.Get("Rallies.Library.NoNameTitle"));
            return;
        }

        var rally = Editor.Read(name, out var problems);
        string target = RallyLibrary.PathFor(_library, name);
        string? replacing = _source == Source.Library ? _sourcePath : null;
        if (File.Exists(target) && !SamePath(target, replacing) &&
            !Dialogs.Confirm(Texts.Get("Rallies.Library.Replace", Path.GetFileName(target)), title))
        {
            return;
        }
        if (replacing is not null && File.Exists(replacing) && !SamePath(target, replacing) &&
            !Dialogs.Confirm(Texts.Get("Rallies.Library.Renamed", Path.GetFileName(target), Path.GetFileName(replacing)), title))
        {
            return;
        }
        if (problems.Count > 0 &&
            !Dialogs.Confirm(Texts.Get("Rallies.Library.SaveAnyway", string.Join("\n• ", problems.Distinct())), title))
        {
            return;
        }

        try
        {
            string path = RallyLibrary.Save(_library, rally, _catalog, replacing, RecycleBin.Send);
            _source = Source.Library;
            _sourcePath = path;
            _sourceEvent = null;
            _cleanJson = CurrentJson();
            RefreshLibrary();
            _quiet = true;
            ListSave.SelectedItem = null;
            _quiet = false;
            ShowSource();
            Status("Rallies.Library.Saved", Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message, Texts.Get("Rallies.Library.SaveError"));
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The rally shown
    // ══════════════════════════════════════════════════════════════════════════

    private void ListSave_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_quiet || ListSave.SelectedItem is not RallyItem item) return;
        if (item.Weekend is null || !ConfirmLeave())
        {
            if (item.Problem is { } problem && item.Weekend is null) Dialogs.Info(problem, item.Title);
            Revert(ListSave, e);
            return;
        }

        string? other = item.EventName == OfflineEvent ? OnlineEvent : OfflineEvent;
        var otherWeekend = ((IEnumerable<RallyItem>)ListSave.ItemsSource).FirstOrDefault(i => i.EventName == other)?.Weekend;
        string name = Texts.Catalog.Calendar(item.Weekend.Calendar) ?? item.Weekend.Calendar;
        Show(Rally.From(item.Weekend.IsCustom ? Texts.Get("Rallies.Changed", name) : name, item.Weekend, otherWeekend),
             Source.Save, item.EventName);

        // the weekend shown is where it goes back, unless the user picks otherwise
        if (_saveWeekends.ContainsKey(item.EventName!))
        {
            ChkOffline.IsChecked = item.EventName == OfflineEvent;
            ChkOnline.IsChecked = item.EventName == OnlineEvent;
        }
    }

    private void ListLibrary_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_quiet || ListLibrary.SelectedItem is not RallyItem item) return;
        if (item.Rally is null || !ConfirmLeave())
        {
            if (item.Rally is null)
            {
                Dialogs.Warn(Texts.Get("Rallies.Library.NotARally", Path.GetFileName(item.Path), item.Problem),
                             Texts.Get("Rallies.Library.UnreadableFile"));
            }
            SelectShownInLibrary();
            return;
        }
        Show(item.Rally, Source.Library, path: item.Path);
        SelectShownInLibrary();   // the list may have been read again while a question was open
    }

    /// <summary>Puts a list's selection back where it was, without loading anything.</summary>
    private void Revert(ListBox list, SelectionChangedEventArgs e)
    {
        _quiet = true;
        list.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
        _quiet = false;
    }

    /// <summary>Shows a rally in the editor, and where it comes from.</summary>
    private void Show(Rally rally, Source source, string? eventName = null, string? path = null)
    {
        _quiet = true;
        if (source != Source.Save) ListSave.SelectedItem = null;
        if (source != Source.Library) ListLibrary.SelectedItem = null;
        TxtName.Text = rally.Name;
        _quiet = false;

        _source = source;
        _sourceEvent = eventName;
        _sourcePath = path;
        Editor.Load(rally);
        Editor.IsEnabled = true;
        TxtName.IsEnabled = true;
        _cleanJson = CurrentJson();
        ShowSource();
        RefreshProblems();
    }

    /// <summary>Nothing picked: the editor stays empty and the buttons that act on a rally do nothing.</summary>
    private void ShowNothing()
    {
        _source = Source.None;
        _sourceEvent = null;
        _sourcePath = null;
        _cleanJson = null;
        _quiet = true;
        TxtName.Text = "";
        ListLibrary.SelectedItem = null;
        _quiet = false;
        Editor.IsEnabled = false;
        TxtName.IsEnabled = false;
        ShowSource();
        ShowProblems([]);
    }

    private void ShowSource()
    {
        TxtSource.Text = _source switch
        {
            Source.Save when _sourceEvent == OnlineEvent => Texts.Get("Rallies.Source.Online"),
            Source.Save => Texts.Get("Rallies.Source.Offline"),
            Source.Library => Texts.Get("Rallies.Source.Library", Path.GetFileName(_sourcePath)),
            Source.New => Texts.Get("Rallies.Source.New"),
            _ => Texts.Get("Rallies.Source.None"),
        };
        BtnDelete.IsEnabled = _source == Source.Library;
        BtnSaveLibrary.IsEnabled = _source != Source.None;
        BtnWrite.IsEnabled = _source != Source.None;
    }

    private string CurrentJson() => RallyFile.ToJson(Editor.Read(TxtName.Text.Trim(), out _), _catalog);

    private bool IsDirty => _source != Source.None && (_cleanJson is null || CurrentJson() != _cleanJson);

    /// <summary>True when the rally shown can be left: nothing changed, or the user lets the changes go.</summary>
    private bool ConfirmLeave() =>
        !IsDirty || Dialogs.Confirm(Texts.Get("Rallies.Leave", TxtName.Text.Trim()), Texts.Get("Rallies.LeaveTitle"));

    /// <summary>
    /// A rally started again from a calendar of the game takes its name; one
    /// already in the library under that name, another file than this rally's,
    /// makes it take the next free one.
    /// </summary>
    private void TakeCalendarName(GameCatalog.CalendarInfo calendar)
    {
        string? own = _source == Source.Library ? _sourcePath : null;
        _quiet = true;
        TxtName.Text = RallyLibrary.FreeName(_library, calendar.Name, own);
        _quiet = false;
    }

    private void TxtName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_quiet) RefreshProblems();
    }

    private void RefreshProblems()
    {
        if (_source == Source.None) return;
        Editor.Read(TxtName.Text.Trim(), out var problems);
        if (TxtName.Text.Trim().Length == 0) problems.Insert(0, Texts.Get("Rallies.Problem.NoName"));
        ShowProblems(problems);
    }

    /// <summary>What the game would not take, on a line of its own above the buttons; none, no line.</summary>
    private void ShowProblems(IReadOnlyList<string> problems)
    {
        TxtProblems.Text = string.Join("  ", problems.Distinct());
        TxtProblems.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Writing into the save
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Writes the rally into the weekends ticked, as every write here does:
    /// refused while the game runs or beside an anti-cheat, a summary to
    /// confirm, the result re-read before it reaches the disk, a backup first.
    /// </summary>
    private void BtnWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_source == Source.None || !ValidateSaveFile()) return;

        var targets = new List<string>();
        if (ChkOffline.IsChecked == true) targets.Add(OfflineEvent);
        if (ChkOnline.IsChecked == true) targets.Add(OnlineEvent);
        bool single = ChkSingle.IsChecked == true;
        if (targets.Count == 0 && !single)
        {
            Dialogs.Warn(Texts.Get("Rallies.Write.NoTarget"), Texts.Get("Rallies.Write.NoTargetTitle"));
            return;
        }

        var rally = Editor.Read(TxtName.Text.Trim(), out var problems);
        if (problems.Count > 0)
        {
            Dialogs.Warn(Texts.Get("Rallies.Write.NotTaken", string.Join("\n• ", problems.Distinct())),
                         Texts.Get("Rallies.Write.NotWritten"));
            return;
        }
        if (!GameClosed() || !AntiCheatGuard.Allows()) return;

        // The seeds and random draws are new at each write (the game draws its own
        // again at each start), drawn once for the weekends, the single-stage modes
        // and their checks alike. So a write always changes the save.
        rally = rally.WithNewDraws(_random);

        try
        {
            byte[] original = File.ReadAllBytes(_savePath);

            // the weekends first, then the single-stage modes, each step on the save the one before left
            var weekends = targets.Count > 0 ? RallyWeekendEdit.Replace(original, rally, targets, _catalog) : null;
            byte[] beforeSingle = weekends?.Data ?? original;
            var stages = single ? SingleStageEdit.Replace(beforeSingle, rally, _catalog) : null;
            byte[] result = stages?.Data ?? beforeSingle;

            var into = new List<string>();
            if (weekends is not null)
            {
                into.AddRange(weekends.Steps.Select(s =>
                    Texts.Get("Rallies.Write.IntoWeekend", Texts.Get(s.Weekend.Online ? "Rallies.Online" : "Rallies.Offline"))));
            }
            if (stages is not null)
            {
                string stage = Texts.Catalog.Stage(rally.Weekend.Stages[0].Stage)?.Name ?? rally.Weekend.Stages[0].Stage;
                into.Add(stages.Events.Count == 0
                    ? Texts.Get("Rallies.Write.IntoStage", stage)
                    : Texts.Get("Rallies.Write.IntoModesStage", string.Join(", ", stages.Events.Select(ModeName)), stage));
            }
            int oldSize = weekends?.Steps[0].Write.OldSizeField ?? stages!.OldSizeField;
            int newSize = stages?.NewSizeField ?? weekends!.Steps[^1].Write.NewSizeField;
            string summary = Texts.Get("Rallies.Write.Summary", rally.Name, string.Join("\n", into), _savePath,
                Describe(rally.Weekend.Calendar, !RallyWeekendEdit.IsGameCalendar(rally.Weekend, _catalog), rally.Weekend.Stages),
                oldSize, newSize);
            if (!Dialogs.Confirm(summary, Texts.Get("Rallies.Write.ConfirmTitle")) || !StillAsRead(original)) return;

            if (!Dialogs.Verified(() =>
            {
                if (weekends is not null) RallyWeekendEdit.Verify(weekends);
                if (stages is not null) SingleStageEdit.Verify(beforeSingle, stages, rally);
            }))
            {
                return;
            }

            Status("Rallies.Write.BackupCreated", Path.GetFileName(Backups.Write(_savePath, original)));
            AtomicFile.Write(_savePath, result);
            Backups.KeepWritten(_savePath, result);
            if (_source == Source.Save && targets.Contains(_sourceEvent!)) _cleanJson = CurrentJson();
            RefreshSave();
            Status("Rallies.Write.Done", result.Length);
        }
        catch (InvalidDataException ex)
        {
            Dialogs.Error(Texts.Get("Rallies.Write.NothingWritten", ex.Message), Texts.Get("Rallies.Write.Refused"));
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message, Texts.Get("Rallies.Write.Error"));
        }
    }

    /// <summary>The name the game's menus give a single-stage mode.</summary>
    private static string ModeName(string eventName) => eventName switch
    {
        SingleStageEdit.OfflineEvent => Texts.Get("Rallies.SingleStage"),
        SingleStageEdit.OnlineEvent => Texts.Get("Rallies.OnlineSingleStage"),
        SingleStageEdit.PracticeEvent => Texts.Get("Rallies.FreePractice"),
        _ => eventName,
    };

    private bool ValidateSaveFile()
    {
        if (string.IsNullOrWhiteSpace(_savePath))
        {
            Dialogs.Warn(Texts.Get("Rallies.Save.FileRequired"), Texts.Get("Rallies.Save.FileRequiredTitle"));
            return false;
        }
        if (!File.Exists(_savePath))
        {
            Dialogs.Error(Texts.Get("Rallies.Save.NotFound", _savePath), Texts.Get("Rallies.Save.NotFoundTitle"));
            return false;
        }
        return true;
    }
}
