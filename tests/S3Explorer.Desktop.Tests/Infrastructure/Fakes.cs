using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;
using S3Explorer.Core.Credentials;
using S3Explorer.Desktop.Services;
using S3Explorer.Desktop.ViewModels;

namespace S3Explorer.Desktop.Tests.Infrastructure;

/// <summary>Scripted answers for dialogs, recording what was asked.</summary>
public sealed class FakeDialogs : IDialogService
{
    public Queue<bool> ConfirmAnswers { get; } = new();
    public Queue<string?> PromptAnswers { get; } = new();
    public Queue<string?> FolderAnswers { get; } = new();
    public Queue<IReadOnlyList<string>> FileAnswers { get; } = new();
    public List<string> Asked { get; } = [];
    public List<DialogViewModel> Shown { get; } = [];

    /// <summary>What a shown dialog does (e.g. fill in and save). Default: cancel.</summary>
    public Func<DialogViewModel, Task<bool>> OnDialog { get; set; } = _ => Task.FromResult(false);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", bool destructive = false)
    {
        Asked.Add($"{title}: {message}");
        return Task.FromResult(ConfirmAnswers.Count > 0 ? ConfirmAnswers.Dequeue() : throw new InvalidOperationException($"Unexpected confirm: {message}"));
    }

    public Task<string?> PromptAsync(string title, string message, string initialValue = "")
    {
        Asked.Add($"{title}: {message}");
        return Task.FromResult(PromptAnswers.Count > 0 ? PromptAnswers.Dequeue() : throw new InvalidOperationException($"Unexpected prompt: {message}"));
    }

    public Task ShowMessageAsync(string title, string message)
    {
        Asked.Add($"{title}: {message}");
        return Task.CompletedTask;
    }

    public Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        Shown.Add(dialog);
        return OnDialog(dialog);
    }

    public Task<IReadOnlyList<string>> PickFilesAsync(string title) => Task.FromResult(FileAnswers.Count > 0 ? FileAnswers.Dequeue() : []);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult(FolderAnswers.Count > 0 ? FolderAnswers.Dequeue() : null);
}

public sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; private set; }
    public Task SetTextAsync(string text) { Text = text; return Task.CompletedTask; }
}

public sealed class FakeLauncher : ILauncher
{
    public List<string> Opened { get; } = [];
    public void Open(string pathOrUrl) => Opened.Add(pathOrUrl);
}

/// <summary>Runs posted work right away, serialised (Core events arrive on worker threads).</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    private readonly object _lock = new();
    public void Post(Action action) { lock (_lock) action(); }
}

public sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = [];
    public string Description => "memory";
    public bool IsKeyring { get; init; } = true;
    public string? Get(string profile) { lock (_secrets) return _secrets.GetValueOrDefault(profile); }
    public void Set(string profile, string secret) { lock (_secrets) _secrets[profile] = secret; }
    public void Delete(string profile) { lock (_secrets) _secrets.Remove(profile); }
}

/// <summary>An isolated app environment: temp config directory, fake platform services.</summary>
public sealed class TestApp : IDisposable
{
    public TestApp(IUiDispatcher? dispatcher = null)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("s3x-app-").FullName;
        Services = new AppServices(
            new ProfileStore(Path.Combine(Directory, "profiles.json")),
            Secrets,
            new CapabilityCache(Path.Combine(Directory, "capabilities.json")),
            new SettingsStore(Path.Combine(Directory, "settings.json")),
            Dialogs, Clipboard, Launcher, dispatcher ?? new ImmediateDispatcher(),
            Path.Combine(Directory, "edits"));
    }

    public string Directory { get; }
    public FakeDialogs Dialogs { get; } = new();
    public FakeClipboard Clipboard { get; } = new();
    public FakeLauncher Launcher { get; } = new();
    public MemorySecrets Secrets { get; } = new();
    public AppServices Services { get; }

    public ConnectionProfile AddProfile(ConnectionProfile profile, string secret)
    {
        Services.Profiles.Upsert(profile);
        Secrets.Set(profile.Name, secret);
        return profile;
    }

    public string LocalDir(string name)
    {
        var path = Path.Combine(Directory, name);
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(Directory, recursive: true); } catch (IOException) { }
    }
}

public static class Wait
{
    public static async Task Until(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(25);
        }
    }
}
