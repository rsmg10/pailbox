using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using S3Explorer.Desktop.ViewModels;
using S3Explorer.Desktop.Views;

namespace S3Explorer.Desktop.Services;

public sealed class AvaloniaDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}

public sealed class ClipboardService(TopLevel topLevel) : IClipboardService
{
    public Task SetTextAsync(string text) => topLevel.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
}

public sealed class ShellLauncher : ILauncher
{
    public void Open(string pathOrUrl) =>
        Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true })?.Dispose();
}

public sealed class DialogService(Window owner) : IDialogService
{
    /// <summary>Which window shows which dialog view model.</summary>
    internal static Window CreateWindow(DialogViewModel dialog) => dialog switch
    {
        ProfileEditorViewModel => new ProfileEditorWindow(),
        ImportProfilesViewModel => new ImportProfilesWindow(),
        PresignViewModel => new PresignWindow(),
        SyncViewModel => new SyncWindow(),
        BucketSettingsViewModel => new BucketSettingsWindow(),
        _ => throw new NotSupportedException($"No window for {dialog.GetType().Name}"),
    };

    public async Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        var window = CreateWindow(dialog);
        window.DataContext = dialog;
        window.Title = dialog.Title;
        dialog.CloseRequested += result => window.Close(result);
        return await window.ShowDialog<bool?>(owner) == true;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", bool destructive = false) =>
        await new MessageWindow(title, message, confirmText, destructive, prompt: null).ShowDialog<string?>(owner) != null;

    public Task<string?> PromptAsync(string title, string message, string initialValue = "") =>
        new MessageWindow(title, message, "OK", false, prompt: initialValue).ShowDialog<string?>(owner);

    public Task ShowMessageAsync(string title, string message) =>
        new MessageWindow(title, message, "OK", false, prompt: null, showCancel: false).ShowDialog<string?>(owner);

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
