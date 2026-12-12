using System.IO;
using System.Security.Cryptography;
using ARTimes.Site;

namespace ARTimes.Online;

/// <summary>Where the account of assettorallytimes.com stands.</summary>
public enum AccountState
{
    /// <summary>No key: Home invites to paste one; Live and Rallies work as ever.</summary>
    NoKey,
    /// <summary>A key, being checked with the site.</summary>
    Checking,
    /// <summary>The site knows the key: <see cref="SiteSession.Account"/> is set.</summary>
    Connected,
    /// <summary>A key, but the site could not be asked (network, site down).</summary>
    Unreachable,
    /// <summary>The key file is there but this Windows account cannot read it.</summary>
    KeyUnreadable,
    /// <summary>The site refuses this version of ARTimes.</summary>
    Outdated,
}

/// <summary>
/// The account of assettorallytimes.com for the whole application: the one site
/// client, the key kept with DPAPI in the data folder, and the account's name.
/// The key itself never leaves this class but for the client's Authorization
/// header and the key file: the screens get <see cref="MaskedKey"/> at most.
/// Used from the UI thread only.
/// </summary>
public sealed class SiteSession
{
    private readonly KeyStore _store = new(DataFolder.Path);
    private string? _key;
    private string? _logged;   // the last state the journal told

    public SiteSession()
    {
        Client = new SiteClient(SiteAddress.Configured, Product.Version, Texts.Current);
        Texts.Changed += () => Client.Language = Texts.Current;
    }

    public SiteClient Client { get; }

    public AccountState State { get; private set; } = AccountState.NoKey;

    /// <summary>The account of the key, once the site named it.</summary>
    public Account? Account { get; private set; }

    /// <summary>Why the last check of the account failed, if it did.</summary>
    public SiteError? LastError { get; private set; }

    /// <summary>The site refused the key that was in use (401): it was forgotten.</summary>
    public bool KeyWasRefused { get; private set; }

    public bool HasKey => _key is not null;

    /// <summary>ARTimes was restarted as administrator under another Windows account than
    /// the player's.</summary>
    public bool OtherAccount { get; init; }

    /// <summary>The key must be left alone: under another Windows account (or as
    /// administrator with a key it cannot read, which Run as administrator leaves no other
    /// sign of), one pasted or removed here would be the player's key file, written for the
    /// wrong account.</summary>
    public bool Locked => OtherAccount || (State == AccountState.KeyUnreadable && Elevation.IsAdministrator);

    /// <summary>"acr_…": the only form of the key ever shown, nothing of it.</summary>
    public string? MaskedKey => _key is null ? null : ApiKey.Mask(_key);

    /// <summary>An error as the journal tells it: its kind, then the site's words.</summary>
    public static string Describe(SiteError error) => $"{error.Kind} ({error})";

    /// <summary>The site's host, as the screens name it ("assettorallytimes.com").</summary>
    public string SiteName => Client.Site.IsDefaultPort ? Client.Site.Host : Client.Site.Authority;

    /// <summary>Raised after any change of the state, the account or the key.</summary>
    public event Action? Changed;

    /// <summary>Raised when a new key is in use: what waited for one may go on.</summary>
    public event Action? KeyReplaced;

    /// <summary>Reads the key kept, and asks the site whose it is.</summary>
    public async Task StartAsync()
    {
        if (LoadKey()) await CheckAsync();
    }

    /// <summary>Reads the key kept, without asking the site: true when there is one in
    /// use. Then <see cref="CheckAsync"/>; sends may go meanwhile.</summary>
    public bool LoadKey()
    {
        var stored = _store.Load();
        if (stored.Unreadable)
        {
            AppLog.Warn("account", "The stored key cannot be read by this Windows account (DPAPI)");
            Set(AccountState.KeyUnreadable);
            return false;
        }
        if (stored.Key is null)
        {
            AppLog.Info("account", "No key stored");
            Set(AccountState.NoKey);
            return false;
        }
        Use(stored.Key);
        return true;
    }

    /// <summary>Asks the site again whose the key is (after a failure, before a refresh).</summary>
    public async Task CheckAsync()
    {
        if (_key is null) return;
        Set(AccountState.Checking);
        var result = await Client.PingAsync();
        if (result.Ok)
        {
            Account = result.Value;
            LastError = null;
            Set(AccountState.Connected);
        }
        else
        {
            Failed(result.Error!);
        }
    }

    /// <summary>What a refusal of the site means for the account: a 401 forgets the
    /// key, a 426 asks for an update, no answer leaves the key as it is.</summary>
    public void Failed(SiteError error)
    {
        switch (error.Kind)
        {
            case SiteErrorKind.KeyRefused when error.KeyGeneration is long refused && refused != Client.KeyGeneration:
                // a late refusal of a key replaced since: the new one stays, and what
                // waited for a key goes on with it
                KeyReplaced?.Invoke();
                return;
        }
        LastError = error;
        switch (error.Kind)
        {
            case SiteErrorKind.KeyRefused:
                ForgetKey(refused: true);
                break;
            case SiteErrorKind.Outdated:
                Set(AccountState.Outdated);
                break;
            case SiteErrorKind.Network or SiteErrorKind.Server or SiteErrorKind.RateLimited:
                if (State != AccountState.Connected) Set(AccountState.Unreachable);
                else Changed?.Invoke();
                break;
            default:
                Changed?.Invoke();
                break;
        }
    }

    /// <summary>
    /// A key pasted (Settings, Home): kept only once the site has named its
    /// account. Null when it is in use, else why not, in the player's language.
    /// </summary>
    public async Task<string?> TryKeyAsync(string pasted)
    {
        string? key = ApiKey.Normalize(pasted);
        if (key is null)
        {
            AppLog.Info("account", "Key pasted: not an account key (does not start with acr_ or is cut)");
            return Texts.Get("Account.NotAKey");
        }
        return await AdoptAsync(key, "pasted");
    }

    /// <summary>True when the companion of Assetto Rally Times keeps a key this
    /// Windows account reads, and ARTimes has none.</summary>
    public bool CompanionKeyAvailable => _key is null && CompanionKey.Find(AppContext.BaseDirectory) is not null;

    /// <summary>Takes the companion's key, checked like a pasted one.</summary>
    public async Task<string?> UseCompanionKeyAsync()
    {
        string? key = CompanionKey.Find(AppContext.BaseDirectory);
        return key is null ? Texts.Get("Account.CompanionGone") : await AdoptAsync(key, "taken from the companion");
    }

    /// <summary>Forgets the key: the player removes it.</summary>
    public void RemoveKey() => ForgetKey(refused: false);

    private async Task<string?> AdoptAsync(string key, string source)
    {
        var result = await Client.PingAsync(key);
        if (!result.Ok)
        {
            var error = result.Error!;
            AppLog.Warn("account", $"Key {source}: not taken, {Describe(error)}");
            if (error.Kind == SiteErrorKind.Outdated) Failed(error);
            return error.Kind == SiteErrorKind.KeyRefused ? Texts.Get("Account.KeyRefused") : SiteTexts.Error(error);
        }
        try
        {
            _store.Save(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // the message names the file at most, never the key
            AppLog.Error("account", $"Key {source}: accepted by the site but not saved", ex);
            return Texts.Get("Account.NotSaved", ex.Message);
        }
        Use(key);
        Account = result.Value;
        LastError = null;
        KeyWasRefused = false;
        AppLog.Info("account", $"Key {source}: saved");
        Set(AccountState.Connected);
        KeyReplaced?.Invoke();
        return null;
    }

    private void Use(string key)
    {
        _key = key;
        Client.UseKey(key);
    }

    private void ForgetKey(bool refused)
    {
        // No key in use (none, or a file this Windows account cannot read): the
        // refusal was ARTimes' own "no key", and the file, maybe another account's
        // good key, stays unless the player removes it.
        if (_key is null && refused)
        {
            Changed?.Invoke();
            return;
        }
        AppLog.Info("account", refused ? "Key refused by the site: forgotten on this PC" : "Key removed by the player");
        _store.Delete();
        _key = null;
        Client.UseKey(null);
        Account = null;
        KeyWasRefused = refused;
        Set(AccountState.NoKey);
    }

    private void Set(AccountState state)
    {
        // said when it changes (Checking aside): a check every few minutes that finds the
        // same account is not news
        string logged = $"{state} {(state == AccountState.Connected ? Account?.Username : null)}";
        if (state != AccountState.Checking && logged != _logged)
        {
            _logged = logged;
            string detail = state switch
            {
                AccountState.Connected => $" as {Account?.Username}",
                AccountState.Unreachable or AccountState.Outdated when LastError is not null => $": {Describe(LastError)}",
                _ => "",
            };
            AppLog.Info("account", $"Account {state}{detail}");
        }
        State = state;
        if (state != AccountState.Connected && state != AccountState.Unreachable) Account = null;
        Changed?.Invoke();
    }
}
