using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace S3Explorer.Core.Credentials;

/// <summary>Where profile secret keys live. Keys are profile names.</summary>
public interface ISecretStore
{
    /// <summary>A short description for the UI, e.g. "GNOME Keyring / KWallet (libsecret)".</summary>
    string Description { get; }

    /// <summary>False for the plain-file fallback, so the UI can warn about it.</summary>
    bool IsKeyring { get; }

    string? Get(string profile);
    void Set(string profile, string secret);
    void Delete(string profile);
}

public static class SecretStores
{
    /// <summary>The OS keyring when available, otherwise a file readable only by the current user.</summary>
    public static ISecretStore CreateDefault(string configDirectory)
    {
        if (OperatingSystem.IsWindows()) return new DpapiSecretStore(Path.Combine(configDirectory, "secrets.dpapi.json"));
        if (OperatingSystem.IsMacOS()) return new MacKeychainSecretStore();
        if (SecretToolSecretStore.IsAvailable()) return new SecretToolSecretStore();
        return new FileSecretStore(Path.Combine(configDirectory, "secrets.json"));
    }
}

/// <summary>Plain JSON file with 0600 permissions. Fallback when no keyring is installed.</summary>
public sealed class FileSecretStore(string path) : ISecretStore
{
    private readonly object _lock = new();

    public string Description => $"file ({path}) — install libsecret-tools to use the system keyring";
    public bool IsKeyring => false;

    public string? Get(string profile)
    {
        lock (_lock) return Load().GetValueOrDefault(profile);
    }

    public void Set(string profile, string secret)
    {
        lock (_lock)
        {
            var all = Load();
            all[profile] = secret;
            Save(all);
        }
    }

    public void Delete(string profile)
    {
        lock (_lock)
        {
            var all = Load();
            if (all.Remove(profile)) Save(all);
        }
    }

    private Dictionary<string, string> Load() =>
        File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : [];

    private void Save(Dictionary<string, string> secrets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        // Create with owner-only permissions *before* writing the secret, so it's never world-readable.
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options)) JsonSerializer.Serialize(stream, secrets);
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Linux keyring (GNOME Keyring, KWallet via libsecret) through the <c>secret-tool</c> CLI.</summary>
public sealed class SecretToolSecretStore(string executable = "secret-tool") : ISecretStore
{
    private const string Service = "s3-explorer";

    public string Description => "system keyring (libsecret)";
    public bool IsKeyring => true;

    public static bool IsAvailable() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => File.Exists(Path.Combine(dir, "secret-tool")));

    public string? Get(string profile)
    {
        var (exit, output) = Run(["lookup", "service", Service, "profile", profile], stdin: null);
        return exit == 0 && output.Length > 0 ? output : null;
    }

    public void Set(string profile, string secret)
    {
        // The secret goes on stdin: command-line arguments are visible to every user via ps.
        var (exit, output) = Run(["store", $"--label=S3 Explorer: {profile}", "service", Service, "profile", profile], secret);
        if (exit != 0) throw new InvalidOperationException($"secret-tool store failed: {output}");
    }

    public void Delete(string profile) => Run(["clear", "service", Service, "profile", profile], stdin: null);

    private (int Exit, string Output) Run(string[] args, string? stdin)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Couldn't start secret-tool.");
        if (stdin != null) process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, process.ExitCode == 0 ? output : error);
    }
}

/// <summary>macOS login keychain through the <c>security</c> CLI.</summary>
public sealed class MacKeychainSecretStore : ISecretStore
{
    private const string Service = "s3-explorer";

    public string Description => "macOS Keychain";
    public bool IsKeyring => true;

    public string? Get(string profile)
    {
        var (exit, output) = Run("find-generic-password", "-s", Service, "-a", profile, "-w");
        return exit == 0 ? output.TrimEnd('\n') : null;
    }

    // `security` only takes the password as an argument (-w); it is briefly visible to processes
    // of the same user, which can read the keychain item anyway.
    public void Set(string profile, string secret) => Run("add-generic-password", "-U", "-s", Service, "-a", profile, "-w", secret);

    public void Delete(string profile) => Run("delete-generic-password", "-s", Service, "-a", profile);

    private static (int, string) Run(params string[] args)
    {
        var info = new ProcessStartInfo("security") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}

/// <summary>Windows: secrets encrypted with DPAPI for the current user.</summary>
public sealed class DpapiSecretStore(string path) : ISecretStore
{
    private readonly FileSecretStore _file = new(path);

    public string Description => "Windows DPAPI (current user)";
    public bool IsKeyring => true;

    public string? Get(string profile) => _file.Get(profile) is { } encrypted ? Unprotect(encrypted) : null;
    public void Set(string profile, string secret) => _file.Set(profile, Protect(secret));
    public void Delete(string profile) => _file.Delete(profile);

    [SupportedOSPlatform("windows")]
    private static string ProtectWindows(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));

    [SupportedOSPlatform("windows")]
    private static string UnprotectWindows(string encrypted) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser));

    private static string Protect(string secret) => OperatingSystem.IsWindows() ? ProtectWindows(secret) : throw new PlatformNotSupportedException();
    private static string Unprotect(string encrypted) => OperatingSystem.IsWindows() ? UnprotectWindows(encrypted) : throw new PlatformNotSupportedException();
}
