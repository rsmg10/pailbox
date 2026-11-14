using System.Text.Json;
using S3Explorer.Core.Transfers;

namespace S3Explorer.Desktop.Services;

public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", bool destructive = false);
    Task<string?> PromptAsync(string title, string message, string initialValue = "");
    Task ShowMessageAsync(string title, string message);

    /// <summary>Shows the window registered for the view model's type. Returns the dialog's result.</summary>
    Task<bool> ShowDialogAsync(ViewModels.DialogViewModel dialog);

    Task<IReadOnlyList<string>> PickFilesAsync(string title);
    Task<string?> PickFolderAsync(string title);
}

public interface IClipboardService
{
    Task SetTextAsync(string text);
}

public interface ILauncher
{
    void Open(string pathOrUrl);
}

/// <summary>Runs work on the UI thread; Core events arrive on worker threads.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

public sealed record AppSettings
{
    public int MaxParallelTransfers { get; init; } = 4;
    public long BandwidthLimitKBps { get; init; }
    public ConflictPolicy UploadConflictPolicy { get; init; } = ConflictPolicy.OverwriteIfDifferent;
    public ConflictPolicy DownloadConflictPolicy { get; init; } = ConflictPolicy.Rename;
    public string? LastProfile { get; init; }
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public AppSettings Load()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Json));
    }
}

public sealed class AppServices(
    Core.Connections.ProfileStore profiles,
    Core.Credentials.ISecretStore secrets,
    Core.Capabilities.CapabilityCache capabilities,
    SettingsStore settings,
    IDialogService dialogs,
    IClipboardService clipboard,
    ILauncher launcher,
    IUiDispatcher dispatcher,
    string tempDirectory)
{
    public Core.Connections.ProfileStore Profiles { get; } = profiles;
    public Core.Credentials.ISecretStore Secrets { get; } = secrets;
    public Core.Capabilities.CapabilityCache Capabilities { get; } = capabilities;
    public SettingsStore Settings { get; } = settings;
    public IDialogService Dialogs { get; } = dialogs;
    public IClipboardService Clipboard { get; } = clipboard;
    public ILauncher Launcher { get; } = launcher;
    public IUiDispatcher Dispatcher { get; } = dispatcher;
    public string TempDirectory { get; } = tempDirectory;
}
