using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pailbox.Core.Browsing;
using Pailbox.Core.Capabilities;
using Pailbox.Core.Editing;
using Pailbox.Core.Operations;
using Pailbox.Core.Transfers;
using Pailbox.Desktop.Services;

namespace Pailbox.Desktop.ViewModels;

public sealed record Breadcrumb(string Name, string Prefix);

public sealed class EntryViewModel(S3Entry entry, bool isDeleted = false)
{
    public S3Entry Entry { get; } = entry;
    public string Key => Entry.Key;
    public string Name => Entry.Name;
    public bool IsFolder => Entry.IsFolder;
    public bool IsDeleted { get; } = isDeleted;
    public string Icon => IsDeleted ? "🗑" : IsFolder ? "📁" : "📄";
    public string SizeText => IsFolder || IsDeleted ? "" : Formatting.Bytes(Entry.Size);
    public long SortSize => IsFolder ? -1 : Entry.Size;
    public string ModifiedText => Formatting.Date(Entry.LastModified);
    public string StorageClass => IsFolder ? "" : Entry.StorageClass ?? "";
    public string DisplayName => IsDeleted ? $"{Name} (deleted)" : Name;
}

/// <summary>Cut/copy within the app: keys plus where they came from.</summary>
public sealed record ObjectClipboard(string Bucket, IReadOnlyList<string> Keys, bool IsCut);

public sealed partial class BrowserViewModel : ViewModelBase, IDisposable
{
    private readonly ConnectionSession _session;
    private readonly AppServices _services;
    private readonly List<EditSession> _edits = [];
    private string? _nextToken;
    private static ObjectClipboard? s_clipboard;

    public BrowserViewModel(ConnectionSession session, AppServices services, string bucket)
    {
        _session = session;
        _services = services;
        Bucket = bucket;
    }

    public string Bucket { get; }
    public ObservableCollection<Breadcrumb> Breadcrumbs { get; } = [];
    public ObservableCollection<EntryViewModel> Entries { get; } = [];

    /// <summary>Entries after the quick filter; this is what the grid shows.</summary>
    public ObservableCollection<EntryViewModel> VisibleEntries { get; } = [];

    /// <summary>Set by the view from the grid's selection.</summary>
    public IList<EntryViewModel> SelectedEntries
    {
        get => _selectedEntries;
        set
        {
            _selectedEntries = value;
            if (Inspector != null || BulkAcl != null) _ = ShowInspectorAsync(null);
        }
    }

    private IList<EntryViewModel> _selectedEntries = [];

    [ObservableProperty] private string _prefix = "";
    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isSearchResults;
    [ObservableProperty] private bool _showDeleted;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private EntryViewModel? _selectedEntry;
    [ObservableProperty] private InspectorViewModel? _inspector;
    [ObservableProperty] private BulkAclViewModel? _bulkAcl;

    public CapabilityReport? Capabilities => _session.CapabilitiesFor(Bucket);
    public bool CanShowDeleted => CapabilityReport.Allows(Capabilities, Capability.Versioning);
    public bool HasClipboard => s_clipboard != null;
    public string Location => $"s3://{Bucket}/{Prefix}";

    // ---------- navigation ----------

    public Task LoadAsync() => NavigateAsync(Prefix);

    [RelayCommand]
    public async Task NavigateAsync(string prefix)
    {
        await RunAsync(async () =>
        {
            prefix = S3Path.NormalizeFolder(prefix);
            var page = await _session.Browser.ListAsync(Bucket, prefix);
            var entries = page.Entries.Select(e => new EntryViewModel(e)).ToList();
            if (ShowDeleted)
            {
                var deleted = await _session.Versions.ListDeletedAsync(Bucket, prefix);
                entries.AddRange(deleted.Where(k => S3Path.Parent(k) == prefix)
                    .Select(k => new EntryViewModel(new S3Entry(Bucket, k, false, 0, null, null, null), isDeleted: true)));
            }

            Prefix = prefix;
            _nextToken = page.NextToken;
            HasMore = page.HasMore;
            IsSearchResults = false;
            Replace(Entries, entries);
            Breadcrumbs.Clear();
            Breadcrumbs.Add(new Breadcrumb(Bucket, ""));
            foreach (var (name, crumbPrefix) in S3Path.Breadcrumbs(prefix)) Breadcrumbs.Add(new Breadcrumb(name, crumbPrefix));
            ApplyFilter();
            Status = page.HasMore ? $"{entries.Count}+ items (more available)" : $"{entries.Count} item(s)";
            OnPropertyChanged(nameof(Location));
        });
    }

    [RelayCommand] private Task Refresh() => NavigateAsync(Prefix);

    [RelayCommand] private Task Up() => NavigateAsync(S3Path.Parent(Prefix));

    [RelayCommand]
    private async Task LoadMore()
    {
        if (_nextToken == null) return;
        await RunAsync(async () =>
        {
            var page = await _session.Browser.ListAsync(Bucket, Prefix, _nextToken);
            foreach (var entry in page.Entries) Entries.Add(new EntryViewModel(entry));
            _nextToken = page.NextToken;
            HasMore = page.HasMore;
            ApplyFilter();
            Status = HasMore ? $"{Entries.Count}+ items (more available)" : $"{Entries.Count} item(s)";
        });
    }

    [RelayCommand]
    private async Task Open(EntryViewModel? entry)
    {
        entry ??= SelectedEntry;
        if (entry == null) return;
        if (entry.IsFolder) await NavigateAsync(entry.Key);
        else if (!entry.IsDeleted) await ShowInspectorAsync(entry);
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnShowDeletedChanged(bool value) => _ = NavigateAsync(Prefix);

    partial void OnSelectedEntryChanged(EntryViewModel? value)
    {
        if (value != null && (Inspector != null || BulkAcl != null)) _ = ShowInspectorAsync(null);
    }

    /// <summary>Searches names under the current folder at any depth (the quick filter only looks at this level).</summary>
    [RelayCommand]
    private async Task Search()
    {
        if (string.IsNullOrWhiteSpace(FilterText)) { await NavigateAsync(Prefix); return; }
        var term = FilterText.Trim();
        await RunAsync(async () =>
        {
            var results = await _session.Browser.SearchAsync(Bucket, Prefix, term);
            Replace(Entries, results.Select(e => new EntryViewModel(e)));
            IsSearchResults = true;
            HasMore = false;
            FilterText = "";
            ApplyFilter();
            Status = results.Count >= 500 ? $"First 500 matches for \"{term}\"" : $"{results.Count} match(es) for \"{term}\"";
        });
    }

    private void ApplyFilter()
    {
        var term = FilterText.Trim();
        Replace(VisibleEntries, term.Length == 0 ? Entries : Entries.Where(e => e.Name.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items.ToList()) target.Add(item);
    }

    private IReadOnlyList<EntryViewModel> Selection() =>
        SelectedEntries.Count > 0 ? SelectedEntries.ToList() : SelectedEntry != null ? [SelectedEntry] : [];

    // ---------- inspector ----------

    /// <summary>
    /// One file → the inspector; a folder or several items → the permissions panel for all of them.
    /// Re-run on selection changes while a panel is open, so the panel follows the selection.
    /// </summary>
    [RelayCommand]
    private async Task ShowInspectorAsync(EntryViewModel? entry)
    {
        var selection = (entry != null ? [entry] : Selection()).Where(e => !e.IsDeleted).ToList();
        if (selection.Count == 0) return;

        if (selection is [{ IsFolder: false } file])
        {
            BulkAcl = null;
            if (Inspector?.Key == file.Key) return;
            var inspector = new InspectorViewModel(_session, _services, Bucket, file.Key);
            Inspector = inspector;
            await inspector.LoadAsync();
            return;
        }

        var keys = selection.Select(e => e.Key).ToList();
        Inspector = null;
        if (BulkAcl != null && BulkAcl.Keys.SequenceEqual(keys)) return;
        BulkAcl = new BulkAclViewModel(_session, _services, Bucket, keys);
    }

    [RelayCommand] private void CloseInspector() { Inspector = null; BulkAcl = null; }

    // ---------- create / rename / delete ----------

    [RelayCommand]
    private async Task NewFolder()
    {
        var name = await _services.Dialogs.PromptAsync("New folder", $"Folder name inside {Location}:");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (await RunAsync(() => _session.Operations.CreateFolderAsync(Bucket, Prefix, name.Trim())))
            await NavigateAsync(Prefix);
    }

    [RelayCommand]
    private async Task Rename()
    {
        if (Selection() is not [var entry] || entry.IsDeleted) return;
        var name = await _services.Dialogs.PromptAsync("Rename", entry.IsFolder
            ? "New name (everything inside the folder is moved):"
            : "New name:", entry.Name);
        if (string.IsNullOrWhiteSpace(name) || name == entry.Name) return;
        if (await RunAsync(async () => await _session.Operations.RenameAsync(Bucket, entry.Key, name.Trim())))
            await NavigateAsync(Prefix);
    }

    [RelayCommand]
    private async Task Delete()
    {
        var selection = Selection().Where(e => !e.IsDeleted).ToList();
        if (selection.Count == 0) return;
        var folders = selection.Count(e => e.IsFolder);
        var what = selection.Count == 1 ? $"\"{selection[0].Name}\"" : $"{selection.Count} items";
        var message = folders > 0
            ? $"Delete {what}? Folders are deleted with everything inside them."
            : $"Delete {what}?";
        if (await _session.Buckets.GetVersioningAsync(Bucket).ContinueWith(t => t.IsCompletedSuccessfully && t.Result == Core.Buckets.VersioningState.Enabled))
            message += " This bucket is versioned, so deleted files can be restored (Show deleted).";
        else
            message += " This can't be undone.";
        if (!await _services.Dialogs.ConfirmAsync("Delete", message, "Delete", destructive: true)) return;

        var deleted = 0;
        if (await RunAsync(async () => deleted = await _session.Operations.DeleteAsync(Bucket, selection.Select(e => e.Key))))
        {
            await NavigateAsync(Prefix);
            Status = $"Deleted {deleted} object(s)";
        }
    }

    [RelayCommand]
    private async Task Undelete(EntryViewModel? entry)
    {
        entry ??= SelectedEntry;
        if (entry is not { IsDeleted: true }) return;
        if (await RunAsync(() => _session.Versions.UndeleteAsync(Bucket, entry.Key)))
        {
            await NavigateAsync(Prefix);
            Status = $"Restored {entry.Name}";
        }
    }

    // ---------- copy / cut / paste ----------

    [RelayCommand]
    private void Copy() => SetClipboard(isCut: false);

    [RelayCommand]
    private void Cut() => SetClipboard(isCut: true);

    private void SetClipboard(bool isCut)
    {
        var keys = Selection().Where(e => !e.IsDeleted).Select(e => e.Key).ToList();
        if (keys.Count == 0) return;
        s_clipboard = new ObjectClipboard(Bucket, keys, isCut);
        OnPropertyChanged(nameof(HasClipboard));
        Status = $"{(isCut ? "Cut" : "Copied")} {keys.Count} item(s) — paste into another folder or bucket";
    }

    [RelayCommand]
    private async Task Paste()
    {
        if (s_clipboard is not { } clip) return;
        var count = 0;
        var ok = await RunAsync(async () =>
        {
            foreach (var key in clip.Keys)
            {
                var destination = S3Path.IsFolder(key) ? S3Path.Folder(Prefix, S3Path.Name(key)) : Prefix + S3Path.Name(key);
                if (clip.Bucket == Bucket && destination == key) destination = CopyName(key); // pasting back into the same folder
                count += await CopyOrMoveAsync(clip, key, destination);
            }
        });
        if (!ok) return;
        if (clip.IsCut) { s_clipboard = null; OnPropertyChanged(nameof(HasClipboard)); }
        await NavigateAsync(Prefix);
        Status = $"{(clip.IsCut ? "Moved" : "Copied")} {count} object(s)";
    }

    /// <summary>"a/report.pdf" → "a/report copy.pdf"; "a/docs/" → "a/docs copy/".</summary>
    internal static string CopyName(string key)
    {
        var parent = S3Path.Parent(key);
        var name = S3Path.Name(key);
        if (S3Path.IsFolder(key)) return S3Path.Folder(parent, name + " copy");
        var extension = Path.GetExtension(name);
        return parent + name[..^extension.Length] + " copy" + extension;
    }

    private async Task<int> CopyOrMoveAsync(ObjectClipboard clip, string key, string destination)
    {
        try
        {
            return clip.IsCut
                ? await _session.Operations.MoveAsync(clip.Bucket, key, Bucket, destination)
                : await _session.Operations.CopyAsync(clip.Bucket, key, Bucket, destination);
        }
        catch (DestinationExistsException e)
        {
            if (!await _services.Dialogs.ConfirmAsync("Replace?", $"\"{S3Path.Name(e.Key)}\" already exists here. Replace it?", "Replace", destructive: true))
                return 0;
            return clip.IsCut
                ? await _session.Operations.MoveAsync(clip.Bucket, key, Bucket, destination, overwrite: true)
                : await _session.Operations.CopyAsync(clip.Bucket, key, Bucket, destination, overwrite: true);
        }
    }

    // ---------- transfers ----------

    [RelayCommand]
    private async Task UploadFiles()
    {
        var files = await _services.Dialogs.PickFilesAsync($"Upload to {Location}");
        UploadPaths(files);
    }

    [RelayCommand]
    private async Task UploadFolder()
    {
        var folder = await _services.Dialogs.PickFolderAsync($"Upload a folder to {Location}");
        if (folder != null) UploadPaths([folder]);
    }

    /// <summary>Files and folders, e.g. dropped onto the list. Folders upload with their structure.</summary>
    public void UploadPaths(IEnumerable<string> paths)
    {
        var policy = _services.Settings.Load().UploadConflictPolicy;
        var count = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) count += _session.Transfers.EnqueueUploadDirectory(path, Bucket, Prefix, policy).Count;
            else if (File.Exists(path)) { _session.Transfers.EnqueueUpload(path, Bucket, Prefix + Path.GetFileName(path), policy); count++; }
        }
        if (count > 0) Status = $"Uploading {count} file(s) to {Location}";
    }

    [RelayCommand]
    private async Task Download()
    {
        var selection = Selection().Where(e => !e.IsDeleted).ToList();
        if (selection.Count == 0) return;
        var folder = await _services.Dialogs.PickFolderAsync("Download to…");
        if (folder == null) return;
        await DownloadToAsync(selection, folder);
    }

    public async Task DownloadToAsync(IReadOnlyList<EntryViewModel> selection, string folder)
    {
        var policy = _services.Settings.Load().DownloadConflictPolicy;
        var count = 0;
        await RunAsync(async () =>
        {
            foreach (var entry in selection)
            {
                if (entry.IsFolder) count += (await _session.Transfers.EnqueueDownloadPrefixAsync(Bucket, entry.Key, folder, policy)).Count;
                else { _session.Transfers.EnqueueDownload(Bucket, entry.Key, Path.Combine(folder, entry.Name), policy); count++; }
            }
        });
        Status = $"Downloading {count} file(s) to {folder}";
    }

    // ---------- links ----------

    [RelayCommand] private Task CopyS3Uri() => CopyLinkAsync(e => Core.Sharing.LinkBuilder.S3Uri(Bucket, e.Key), "S3 URI");
    [RelayCommand] private Task CopyUrl() => CopyLinkAsync(e => _session.Links.ObjectUrl(Bucket, e.Key), "URL");
    [RelayCommand] private Task CopyCliCommand() => CopyLinkAsync(e => _session.Links.AwsCliCopyCommand(Bucket, e.Key), "aws CLI command");

    [RelayCommand]
    private Task CopyPublicUrl()
    {
        if (_session.Profile.PublicBaseUrl == null)
        {
            ErrorMessage = "This profile has no custom domain. Set \"Public base URL\" in the profile to get public links.";
            return Task.CompletedTask;
        }
        return CopyLinkAsync(e => _session.Links.PublicUrl(Bucket, e.Key)!, "public URL");
    }

    private async Task CopyLinkAsync(Func<EntryViewModel, string> link, string what)
    {
        var selection = Selection();
        if (selection.Count == 0) return;
        await _services.Clipboard.SetTextAsync(string.Join(Environment.NewLine, selection.Select(link)));
        Status = $"Copied {what}{(selection.Count > 1 ? "s" : "")} to the clipboard";
    }

    [RelayCommand]
    private async Task Presign()
    {
        if (Selection() is not [{ IsFolder: false, IsDeleted: false } entry]) return;
        await _services.Dialogs.ShowDialogAsync(new PresignViewModel(_session, _services, Bucket, entry.Key));
    }

    [RelayCommand]
    private async Task PresignUpload()
    {
        var name = await _services.Dialogs.PromptAsync("Upload link", $"File name the recipient will upload to {Location}:");
        if (string.IsNullOrWhiteSpace(name)) return;
        await _services.Dialogs.ShowDialogAsync(new PresignViewModel(_session, _services, Bucket, Prefix + name.Trim(), upload: true));
    }

    // ---------- edit in place ----------

    [RelayCommand]
    private async Task EditExternally()
    {
        if (Selection() is not [{ IsFolder: false, IsDeleted: false } entry]) return;
        await RunAsync(async () =>
        {
            var edit = await EditSession.StartAsync(_session.Client, Bucket, entry.Key, _services.TempDirectory);
            edit.Uploaded += () => _services.Dispatcher.Post(async () =>
            {
                await NavigateAsync(Prefix);
                Status = $"Saved {entry.Name} back to {Bucket} at {DateTime.Now:HH:mm:ss}";
            });
            edit.UploadFailed += e => _services.Dispatcher.Post(() => ErrorMessage = $"Couldn't save {entry.Name}: {Describe(e)}");
            _edits.Add(edit);
            _services.Launcher.Open(edit.LocalPath);
            Status = $"Editing {entry.Name} — changes are uploaded each time you save";
        });
    }

    // ---------- dialogs ----------

    [RelayCommand]
    private Task Sync() => _services.Dialogs.ShowDialogAsync(new SyncViewModel(_session, _services, Bucket, Prefix));

    /// <summary>Called when a transfer finishes, to show new uploads without a manual refresh.</summary>
    public void OnTransferCompleted(TransferItem item)
    {
        if (item.Direction == TransferDirection.Upload && item.Bucket == Bucket && item.Key.StartsWith(Prefix, StringComparison.Ordinal) && !IsSearchResults)
            _refreshPending ??= RefreshSoonAsync();
    }

    private Task? _refreshPending;

    private async Task RefreshSoonAsync()
    {
        await Task.Delay(400); // batch many small uploads into one refresh
        _refreshPending = null;
        await NavigateAsync(Prefix);
    }

    public void Dispose()
    {
        foreach (var edit in _edits) edit.Dispose();
        _edits.Clear();
    }
}
