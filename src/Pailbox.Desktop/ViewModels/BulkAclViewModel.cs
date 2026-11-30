using Amazon.S3;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pailbox.Core.Permissions;
using Pailbox.Desktop.Services;

namespace Pailbox.Desktop.ViewModels;

/// <summary>
/// Side panel for a folder or a multi-selection. S3 folders have no ACL of their own, so a folder means
/// every object inside it; files mean themselves.
/// </summary>
public sealed partial class BulkAclViewModel(ConnectionSession session, AppServices services, string bucket, IReadOnlyList<string> keys)
    : ViewModelBase
{
    public static IReadOnlyList<S3CannedACL> CannedAcls => AclService.CannedAcls;

    public string Bucket { get; } = bucket;

    /// <summary>Object keys and folder prefixes (ending in <c>/</c>).</summary>
    public IReadOnlyList<string> Keys { get; } = keys;

    private int FolderCount => Keys.Count(k => k.EndsWith('/'));
    private int FileCount => Keys.Count - FolderCount;

    public string Title => Keys is [var only] ? Core.Browsing.S3Path.Name(only.TrimEnd('/')) + (only.EndsWith('/') ? "/" : "") : $"{Keys.Count} items selected";

    public string Summary => $"{Describe(FileCount, FolderCount)} in {Bucket}";

    public string Explanation => FolderCount > 0
        ? "Folders don't have permissions of their own: this sets the ACL on every file inside each selected folder and its subfolders. Files uploaded later get the default ACL."
        : "Sets the same ACL on every selected file.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private S3CannedACL? _selectedCannedAcl;

    [ObservableProperty] private string? _savedMessage;
    [ObservableProperty] private string? _progressText;

    private bool CanApply() => SelectedCannedAcl != null;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task Apply()
    {
        if (SelectedCannedAcl is not { } acl) return;
        var scope = FolderCount > 0
            ? $"{Describe(FileCount, FolderCount)}, including everything inside the folders"
            : Describe(FileCount, 0);
        var warning = acl == S3CannedACL.Private
            ? "Anything here that is public now will stop being publicly readable."
            : "Anyone with a file's URL may be able to read it.";
        if (!await services.Dialogs.ConfirmAsync("Change permissions",
                $"Set {acl.Value} on {scope} in {Bucket}?\n{warning}", "Apply",
                destructive: acl != S3CannedACL.Private))
            return;

        SavedMessage = null;
        var count = 0;
        var progress = new Progress<int>(n => services.Dispatcher.Post(() => ProgressText = $"Updated {n} file(s)…"));
        if (await RunAsync(async () => count = await session.Acls.SetCannedAclAsync(Bucket, Keys, acl, progress)))
            SavedMessage = count == 0 ? "No files to change." : $"{acl.Value} set on {count} file(s).";
        ProgressText = null;
    }

    private static string Describe(int files, int folders) => (files, folders) switch
    {
        (0, _) => Plural(folders, "folder"),
        (_, 0) => Plural(files, "file"),
        _ => $"{Plural(files, "file")} and {Plural(folders, "folder")}",
    };

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
