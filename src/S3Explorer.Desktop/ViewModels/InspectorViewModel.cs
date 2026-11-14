using System.Collections.ObjectModel;
using Amazon.S3;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Browsing;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Operations;
using S3Explorer.Core.Permissions;
using S3Explorer.Core.Versions;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed partial class KeyValueRow : ObservableObject
{
    [ObservableProperty] private string _key = "";
    [ObservableProperty] private string _value = "";
}

public sealed partial class GrantRow : ObservableObject
{
    public static IReadOnlyList<GranteeKind> Kinds { get; } = Enum.GetValues<GranteeKind>();
    public static IReadOnlyList<AclPermission> Permissions { get; } = Enum.GetValues<AclPermission>();

    [ObservableProperty] private GranteeKind _kind = GranteeKind.User;
    [ObservableProperty] private string _grantee = "";
    [ObservableProperty] private AclPermission _permission = AclPermission.Read;
    public string? DisplayName { get; init; }
    public string Label => new AclGrant(Kind, Grantee, DisplayName, Permission).GranteeLabel;

    public AclGrant ToGrant() => new(Kind, Grantee.Trim(), DisplayName, Permission);
}

public sealed class VersionRow(ObjectVersion version)
{
    public ObjectVersion Version { get; } = version;
    public string Id => Version.VersionId;
    public string ShortId => Version.VersionId.Length > 12 ? Version.VersionId[..12] + "…" : Version.VersionId;
    public string Modified => Formatting.Date(Version.LastModified);
    public string Size => Version.IsDeleteMarker ? "" : Formatting.Bytes(Version.Size);
    public string Label => Version.IsDeleteMarker ? "delete marker" : Version.IsLatest ? "current" : "";
    public bool CanRestore => !Version.IsLatest && !Version.IsDeleteMarker;
}

/// <summary>Side panel for one object: general info, links, headers/metadata, tags, permissions, versions.</summary>
public sealed partial class InspectorViewModel(ConnectionSession session, AppServices services, string bucket, string key) : ViewModelBase
{
    public static IReadOnlyList<string> StorageClasses { get; } =
        ["STANDARD", "STANDARD_IA", "ONEZONE_IA", "INTELLIGENT_TIERING", "GLACIER_IR", "GLACIER", "DEEP_ARCHIVE", "REDUCED_REDUNDANCY"];

    public static IReadOnlyList<S3CannedACL> CannedAcls => AclService.CannedAcls;

    public string Bucket { get; } = bucket;
    public string Key { get; } = key;
    public string Name => S3Path.Name(Key);

    public ObservableCollection<KeyValueRow> Metadata { get; } = [];
    public ObservableCollection<KeyValueRow> Tags { get; } = [];
    public ObservableCollection<GrantRow> Grants { get; } = [];
    public ObservableCollection<VersionRow> Versions { get; } = [];

    [ObservableProperty] private ObjectProperties? _properties;
    [ObservableProperty] private string? _contentType;
    [ObservableProperty] private string? _cacheControl;
    [ObservableProperty] private string? _contentDisposition;
    [ObservableProperty] private string? _contentEncoding;
    [ObservableProperty] private string? _storageClass;
    [ObservableProperty] private string _sizeText = "";
    [ObservableProperty] private string _modifiedText = "";

    [ObservableProperty] private string? _tagsMessage;
    [ObservableProperty] private string? _aclMessage;
    [ObservableProperty] private string? _versionsMessage;
    [ObservableProperty] private string? _owner;
    [ObservableProperty] private bool _isPublicRead;
    [ObservableProperty] private S3CannedACL? _selectedCannedAcl;
    [ObservableProperty] private string? _savedMessage;

    public string S3Uri => Core.Sharing.LinkBuilder.S3Uri(Bucket, Key);
    public string ObjectUrl => session.Links.ObjectUrl(Bucket, Key);
    public string? PublicUrl => session.Links.PublicUrl(Bucket, Key);

    private CapabilityReport? Report => session.CapabilitiesFor(Bucket);
    public bool TagsAvailable => CapabilityReport.Allows(Report, Capability.ObjectTagging) && TagsMessage == null;
    public bool AclAvailable => CapabilityReport.Allows(Report, Capability.ObjectAcl) && AclMessage == null;
    public bool VersionsAvailable => CapabilityReport.Allows(Report, Capability.Versioning) && VersionsMessage == null;
    public bool MetadataAvailable => CapabilityReport.Allows(Report, Capability.MetadataReplace);

    public async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var properties = await session.Properties.GetAsync(Bucket, Key);
            Properties = properties;
            ContentType = properties.ContentType;
            CacheControl = properties.CacheControl;
            ContentDisposition = properties.ContentDisposition;
            ContentEncoding = properties.ContentEncoding;
            StorageClass = properties.StorageClass;
            SizeText = $"{Formatting.Bytes(properties.Size)} ({properties.Size:N0} bytes)";
            ModifiedText = Formatting.Date(properties.LastModified);
            Metadata.Clear();
            foreach (var (k, v) in properties.Metadata) Metadata.Add(new KeyValueRow { Key = k, Value = v });
        });
        await Task.WhenAll(LoadTagsAsync(), LoadAclAsync(), LoadVersionsAsync());
    }

    private async Task LoadTagsAsync()
    {
        if (!CapabilityReport.Allows(Report, Capability.ObjectTagging)) { TagsMessage = Unsupported("tags"); return; }
        await Section(m => TagsMessage = m, async () =>
        {
            var tags = await session.Properties.GetTagsAsync(Bucket, Key);
            Tags.Clear();
            foreach (var (k, v) in tags) Tags.Add(new KeyValueRow { Key = k, Value = v });
        });
    }

    private async Task LoadAclAsync()
    {
        if (!CapabilityReport.Allows(Report, Capability.ObjectAcl)) { AclMessage = Unsupported("object ACLs") + " Use a bucket policy to control access instead."; return; }
        await Section(m => AclMessage = m, async () =>
        {
            var acl = await session.Acls.GetObjectAclAsync(Bucket, Key);
            ApplyAcl(acl);
        });
    }

    private AclInfo? _acl;

    private void ApplyAcl(AclInfo acl)
    {
        _acl = acl;
        Owner = acl.OwnerName is { Length: > 0 } name ? $"{name} ({acl.OwnerId})" : acl.OwnerId;
        IsPublicRead = acl.IsPublicRead;
        Grants.Clear();
        foreach (var g in acl.Grants) Grants.Add(new GrantRow { Kind = g.Kind, Grantee = g.Grantee, Permission = g.Permission, DisplayName = g.DisplayName });
    }

    private async Task LoadVersionsAsync()
    {
        if (!CapabilityReport.Allows(Report, Capability.Versioning)) { VersionsMessage = Unsupported("versioning"); return; }
        await Section(m => VersionsMessage = m, async () =>
        {
            var versions = await session.Versions.ListAsync(Bucket, Key);
            Versions.Clear();
            foreach (var v in versions) Versions.Add(new VersionRow(v));
            if (versions.Count <= 1 && versions.All(v => v.VersionId == "null"))
                VersionsMessage = "Versioning is off for this bucket — turn it on in Bucket settings to keep history.";
        });
    }

    /// <summary>Loads one section; its failure only affects that section's message.</summary>
    private async Task Section(Action<string?> setMessage, Func<Task> load)
    {
        setMessage(null);
        try
        {
            await load();
        }
        catch (FeatureNotSupportedException e)
        {
            session.MarkUnsupported(Bucket, e);
            setMessage(e.Message);
        }
        catch (Exception e)
        {
            setMessage(Describe(e));
        }
        RaiseAvailability();
    }

    private static string Unsupported(string what) => $"This storage provider doesn't support {what}.";

    private void RaiseAvailability()
    {
        OnPropertyChanged(nameof(TagsAvailable));
        OnPropertyChanged(nameof(AclAvailable));
        OnPropertyChanged(nameof(VersionsAvailable));
    }

    protected override void OnFailed(Exception e)
    {
        if (e is FeatureNotSupportedException f) { session.MarkUnsupported(Bucket, f); OnPropertyChanged(nameof(MetadataAvailable)); }
    }

    // ---------- metadata ----------

    [RelayCommand] private void AddMetadata() => Metadata.Add(new KeyValueRow());
    [RelayCommand] private void RemoveMetadata(KeyValueRow row) => Metadata.Remove(row);

    [RelayCommand]
    private async Task SaveMetadata()
    {
        var update = new MetadataUpdate(Blank(ContentType), Blank(CacheControl), Blank(ContentDisposition), Blank(ContentEncoding),
            Metadata.Where(r => r.Key.Trim().Length > 0).ToDictionary(r => r.Key.Trim().ToLowerInvariant(), r => r.Value),
            StorageClass != Properties?.StorageClass ? StorageClass : null);
        if (await RunAsync(() => session.Properties.UpdateMetadataAsync(Bucket, Key, update)))
        {
            await LoadAsync();
            SavedMessage = "Headers and metadata saved.";
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ---------- tags ----------

    [RelayCommand] private void AddTag() => Tags.Add(new KeyValueRow());
    [RelayCommand] private void RemoveTag(KeyValueRow row) => Tags.Remove(row);

    [RelayCommand]
    private async Task SaveTags()
    {
        var tags = Tags.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value);
        if (await RunAsync(() => session.Properties.SetTagsAsync(Bucket, Key, tags)))
        {
            await LoadTagsAsync();
            SavedMessage = "Tags saved.";
        }
    }

    // ---------- permissions ----------

    [RelayCommand]
    private async Task ApplyCannedAcl()
    {
        if (SelectedCannedAcl is not { } acl) return;
        if (await RunAsync(() => session.Acls.SetObjectCannedAclAsync(Bucket, Key, acl)))
        {
            await LoadAclAsync();
            SavedMessage = $"ACL set to {acl.Value}.";
        }
        else RaiseAvailability();
    }

    [RelayCommand] private void AddGrant() => Grants.Add(new GrantRow());
    [RelayCommand] private void RemoveGrant(GrantRow row) => Grants.Remove(row);

    [RelayCommand]
    private void AddPublicRead()
    {
        if (!Grants.Any(g => g.Grantee == AclGrant.AllUsersUri && g.Permission == AclPermission.Read))
            Grants.Add(new GrantRow { Kind = GranteeKind.Group, Grantee = AclGrant.AllUsersUri, Permission = AclPermission.Read });
    }

    [RelayCommand]
    private async Task SaveGrants()
    {
        if (_acl == null) return;
        var acl = _acl with { Grants = Grants.Where(g => g.Grantee.Trim().Length > 0).Select(g => g.ToGrant()).ToList() };
        if (await RunAsync(() => session.Acls.SetObjectAclAsync(Bucket, Key, acl)))
        {
            await LoadAclAsync();
            SavedMessage = "Permissions saved.";
        }
        else RaiseAvailability();
    }

    // ---------- versions ----------

    [RelayCommand]
    private async Task RestoreVersion(VersionRow row)
    {
        if (!await services.Dialogs.ConfirmAsync("Restore version", $"Make the version from {row.Modified} the current one? The current content stays in the history.", "Restore"))
            return;
        if (await RunAsync(() => session.Versions.RestoreAsync(Bucket, Key, row.Id)))
        {
            await LoadAsync();
            SavedMessage = "Version restored.";
        }
    }

    [RelayCommand]
    private async Task DeleteVersion(VersionRow row)
    {
        if (!await services.Dialogs.ConfirmAsync("Delete version permanently",
                $"Permanently delete the version from {row.Modified}? This can't be undone.", "Delete", destructive: true))
            return;
        if (await RunAsync(() => session.Versions.DeletePermanentlyAsync(Bucket, Key, row.Id)))
            await LoadVersionsAsync();
    }

    [RelayCommand]
    private async Task DownloadVersion(VersionRow row)
    {
        var folder = await services.Dialogs.PickFolderAsync($"Download this version of {Name} to…");
        if (folder == null) return;
        var extension = Path.GetExtension(Name);
        var fileName = $"{Name[..^extension.Length]} ({row.Modified.Replace(':', '-')}){extension}";
        session.Transfers.EnqueueDownload(Bucket, Key, Path.Combine(folder, fileName), Core.Transfers.ConflictPolicy.Rename, row.Id);
        SavedMessage = $"Downloading version to {folder}";
    }

    // ---------- links ----------

    [RelayCommand]
    private async Task CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        await services.Clipboard.SetTextAsync(text);
        SavedMessage = "Copied to the clipboard.";
    }

    [RelayCommand]
    private Task Presign() => services.Dialogs.ShowDialogAsync(new PresignViewModel(session, services, Bucket, Key));
}
