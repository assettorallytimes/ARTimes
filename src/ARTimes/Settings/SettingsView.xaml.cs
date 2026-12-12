using System.Windows;
using System.Windows.Controls;
using ARTimes.Online;
using ARTimes.Site;

namespace ARTimes.Settings;

public partial class SettingsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly SiteSession _site;
    private readonly bool _ready;
    private bool _busy;

    /// <summary>The Settings screen: theme, language, data folder and the account's key.</summary>
    public SettingsView(AppSettings settings, SiteSession site)
    {
        _settings = settings;
        _site = site;
        InitializeComponent();
        Select(ThemeBox, settings.Theme.ToString());
        Select(LanguageBox, Texts.Current);
        VersionText.Text = Product.Version;
        CheckUpdatesBox.IsChecked = settings.CheckUpdates;
        DataFolderBox.Text = DataFolder.Path;
        _ready = true;

        ShowAccount();
        _site.Changed += ShowAccount;
        Texts.Changed += ShowAccount;
        IsVisibleChanged += (_, e) =>
        {
            // the companion may have been set up meanwhile
            if (e.NewValue is true) ShowAccount();
        };
    }

    private static void Select(ComboBox box, string tag)
        => box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag)
                              ?? box.Items[0];

    private static string TagOf(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

    /// <summary>The player turned the update checks on or off.</summary>
    public event Action? CheckUpdatesChanged;

    private void CheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.CheckUpdates = CheckUpdatesBox.IsChecked == true;
        _settings.Save();
        CheckUpdatesChanged?.Invoke();
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _settings.Theme = Enum.Parse<ThemeChoice>(TagOf(ThemeBox));
        Theme.Apply(_settings.Theme);
        _settings.Save();
    }

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _settings.Language = TagOf(LanguageBox);
        Texts.Use(_settings.Language);
        _settings.Save();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
        => Shell.TryOpen(DataFolder.Path);

    // ── Account ───────────────────────────────────────────────────────────────

    /// <summary>The account as the session knows it: its name, the key masked, the site.</summary>
    private void ShowAccount()
    {
        AccountNameText.Text = _site.Account?.Shown ?? Texts.Get("Settings.Account.None");
        MaskedKeyText.Text = _site.MaskedKey ?? Texts.Get("Settings.Account.NoKey");
        SiteNameText.Text = _site.SiteName;
        bool locked = _site.Locked;
        RemoveKeyBtn.IsEnabled = !_busy && !locked && (_site.HasKey || _site.State == AccountState.KeyUnreadable);

        string? state = locked ? Texts.Get("Account.State.OtherAccount") : _site.State switch
        {
            AccountState.Checking => Texts.Get("Account.State.Checking"),
            AccountState.Unreachable => Texts.Get("Account.State.Unreachable",
                _site.LastError is { } error ? SiteTexts.Error(error) : ""),
            AccountState.KeyUnreadable => Texts.Get("Account.State.Unreadable"),
            AccountState.Outdated => Texts.Get("Site.Error.Outdated"),
            AccountState.NoKey when _site.KeyWasRefused => Texts.Get("Account.State.Refused"),
            _ => null,
        };
        AccountStateText.Text = state ?? "";
        AccountStateText.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
        AccountStateText.SetResourceReference(TextBlock.ForegroundProperty,
            locked || _site.State is AccountState.KeyUnreadable or AccountState.Outdated || _site.KeyWasRefused
                ? "Brush.Danger" : "Brush.Muted");

        CompanionPanel.Visibility = _site.CompanionKeyAvailable ? Visibility.Visible : Visibility.Collapsed;
        UseCompanionBtn.IsEnabled = !_busy && !locked;
        VerifyKeyBtn.IsEnabled = !_busy && !locked && KeyBox.Password.Trim().Length > 0;
        KeyBox.IsEnabled = !_busy && !locked;
    }

    private void KeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        VerifyKeyBtn.IsEnabled = !_busy && KeyBox.Password.Trim().Length > 0;
        Message(null);
    }

    /// <summary>The key pasted is asked to the site first; it is kept only once the site named its account.</summary>
    private async void VerifyKey_Click(object sender, RoutedEventArgs e)
    {
        string pasted = KeyBox.Password;
        if (pasted.Trim().Length == 0) return;
        await RunAsync(() => _site.TryKeyAsync(pasted), clearBox: true);
    }

    private async void UseCompanion_Click(object sender, RoutedEventArgs e)
        => await RunAsync(_site.UseCompanionKeyAsync, clearBox: false);

    private async Task RunAsync(Func<Task<string?>> adopt, bool clearBox)
    {
        _busy = true;
        Message(Texts.Get("Account.State.Checking"), problem: false);
        ShowAccount();
        string? refused;
        try { refused = await adopt(); }
        catch (Exception ex)
        {
            // said here, and the account shown again rather than "checking" for ever
            AppLog.Error("account", "Checking the key", ex);
            refused = ex.Message;
        }
        finally { _busy = false; }
        if (refused is null)
        {
            if (clearBox) KeyBox.Clear();
            Message(Texts.Get("Account.Connected", _site.Account?.Shown ?? ""), problem: false);
        }
        else
        {
            Message(refused, problem: true);
        }
        ShowAccount();
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(Window.GetWindow(this), Texts.Get("Settings.Account.Remove.Confirm"),
            Texts.Get("Settings.Account.Remove"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        _site.RemoveKey();
        Message(Texts.Get("Settings.Account.Removed"), problem: false);
    }

    private void Message(string? text, bool problem = false)
    {
        AccountMessage.Text = text ?? "";
        AccountMessage.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        AccountMessage.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Brush.Danger" : "Brush.Muted");
    }
}
