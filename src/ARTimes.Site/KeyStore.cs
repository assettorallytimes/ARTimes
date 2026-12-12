using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>What <see cref="KeyStore.Load"/> found: a key, nothing, or a file this
/// Windows account cannot read (written by another account or on another PC, as
/// when Windows elevates ARTimes with an administrator's account).</summary>
public readonly record struct StoredKey(string? Key, bool Unreadable)
{
    public override string ToString() => Key is null ? (Unreadable ? "unreadable" : "none") : ApiKey.Mask(Key);
}

/// <summary>
/// The account key in ARTimes' data folder, in a file of its own, encrypted with
/// DPAPI for the Windows user: copied to another PC or account, it does not
/// read. Written in one rename, never half.
/// </summary>
public sealed class KeyStore(string folder)
{
    public const string FileName = "account.key";

    // Ties the file to ARTimes: another program of the same user cannot read it
    // by mistake without knowing this.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ARTimes.apikey.v1");

    public string Path { get; } = System.IO.Path.Combine(folder, FileName);

    public bool Exists => File.Exists(Path);

    [SupportedOSPlatform("windows")]
    public StoredKey Load()
    {
        byte[] data;
        try
        {
            if (!File.Exists(Path)) return new StoredKey(null, false);
            data = File.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StoredKey(null, true);
        }
        string? key = Decrypt(data, Entropy);
        return key is null ? new StoredKey(null, true) : new StoredKey(key, false);
    }

    /// <exception cref="ArgumentException">Not shaped as a key.</exception>
    [SupportedOSPlatform("windows")]
    public void Save(string key)
    {
        if (!ApiKey.IsValid(key)) throw new ArgumentException("Not an account key of the site.", nameof(key));
        byte[] plain = Encoding.UTF8.GetBytes(key);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            AtomicFile.Write(Path, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Forgets the key: after a 401, or when the player removes it.</summary>
    public void Delete()
    {
        try { File.Delete(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A key DPAPI decrypts with <paramref name="entropy"/>, or null.</summary>
    [SupportedOSPlatform("windows")]
    internal static string? Decrypt(byte[] data, byte[] entropy)
    {
        byte[] plain;
        try { plain = ProtectedData.Unprotect(data, entropy, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return null; }
        try { return KeyOf(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>The key in decrypted bytes (UTF-8 text, spaces around it dropped), or
    /// null when they hold anything else.</summary>
    internal static string? KeyOf(byte[] plain)
    {
        try { return ApiKey.Normalize(new UTF8Encoding(false, true).GetString(plain)); }
        catch (DecoderFallbackException) { return null; }
    }
}

/// <summary>
/// The key the companion of Assetto Rally Times keeps, offered on ARTimes' first
/// run without a key: <c>secrets.dat</c>, DPAPI for the current user under the
/// companion's entropy. ARTimes reads the file only; it checks the key with ping
/// and keeps its own copy. Both applications then share the key: revoking it
/// stops both.
/// </summary>
public static class CompanionKey
{
    public const string FileName = "secrets.dat";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AcrCompanion.apikey.v1");

    /// <summary>
    /// Where the companion keeps its file, in the order it looks itself: the folder
    /// <c>%ACR_TOOL_DATA%</c> names, beside its exe (the companion often sits in
    /// ARTimes' folder: <paramref name="besideExe"/>), then
    /// <c>%LocalAppData%\AcrDataTool</c>. Blank folders are skipped, duplicates
    /// named once.
    /// </summary>
    public static IReadOnlyList<string> CandidatePaths(string? besideExe, string? acrToolData, string? localAppData)
    {
        var folders = new List<string>();
        if (!string.IsNullOrWhiteSpace(acrToolData)) folders.Add(acrToolData.Trim());
        if (!string.IsNullOrWhiteSpace(besideExe)) folders.Add(besideExe.Trim());
        if (!string.IsNullOrWhiteSpace(localAppData)) folders.Add(Path.Combine(localAppData.Trim(), "AcrDataTool"));
        return [.. folders.Select(f => Path.Combine(f, FileName)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The places of <see cref="CandidatePaths(string?, string?, string?)"/>,
    /// from this process's environment.</summary>
    public static IReadOnlyList<string> CandidatePaths(string? besideExe)
        => CandidatePaths(besideExe, Environment.GetEnvironmentVariable("ACR_TOOL_DATA"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The first key found and readable, or null: no companion, another
    /// Windows account's file, or something else than a key in it.</summary>
    [SupportedOSPlatform("windows")]
    public static string? Find(string? besideExe)
    {
        foreach (string path in CandidatePaths(besideExe))
        {
            byte[] data;
            try
            {
                if (!File.Exists(path)) continue;
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (KeyStore.Decrypt(data, Entropy) is string key) return key;
        }
        return null;
    }
}
