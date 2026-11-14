using System.Collections.ObjectModel;
using System.Text.Json;
using Amazon.S3;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Buckets;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Permissions;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed partial class CorsRuleRow : ObservableObject
{
    [ObservableProperty] private string _origins = "*";
    [ObservableProperty] private string _methods = "GET";
    [ObservableProperty] private string _allowedHeaders = "";
    [ObservableProperty] private string _exposeHeaders = "";
    [ObservableProperty] private int? _maxAgeSeconds;

    public static CorsRuleRow From(CorsRuleModel r) => new()
    {
        Origins = string.Join(", ", r.AllowedOrigins), Methods = string.Join(", ", r.AllowedMethods),
        AllowedHeaders = string.Join(", ", r.AllowedHeaders), ExposeHeaders = string.Join(", ", r.ExposeHeaders), MaxAgeSeconds = r.MaxAgeSeconds,
    };

    public CorsRuleModel ToModel() => new(Formatting.SplitList(Origins), Formatting.SplitList(Methods).Select(m => m.ToUpperInvariant()).ToList(),
        Formatting.SplitList(AllowedHeaders), Formatting.SplitList(ExposeHeaders), MaxAgeSeconds);
}

public sealed partial class LifecycleRuleRow : ObservableObject
{
    [ObservableProperty] private string _id = "";
    [ObservableProperty] private string _prefix = "";
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private int? _expirationDays;
    [ObservableProperty] private int? _noncurrentDays;
    [ObservableProperty] private int? _abortMultipartDays;
    public bool IsAdvanced { get; init; }
    public bool IsEditable => !IsAdvanced;

    public static LifecycleRuleRow From(LifecycleRuleModel r) => new()
    {
        Id = r.Id, Prefix = r.Prefix, Enabled = r.Enabled, ExpirationDays = r.ExpirationDays,
        NoncurrentDays = r.NoncurrentVersionExpirationDays, AbortMultipartDays = r.AbortIncompleteMultipartUploadDays, IsAdvanced = r.HasAdvancedSettings,
    };

    public LifecycleRuleModel ToModel() =>
        new(Id.Trim(), Prefix.Trim(), Enabled, ExpirationDays, NoncurrentDays, AbortMultipartDays, IsAdvanced);
}

public sealed record PolicyTemplate(string Name, Func<string, string> Build);

/// <summary>Bucket-level settings: versioning, policy, CORS, lifecycle, ACL. Each section loads and fails independently.</summary>
public sealed partial class BucketSettingsViewModel(ConnectionSession session, AppServices services, string bucket) : DialogViewModel
{
    public override string Title => $"Bucket settings — {Bucket}";
    public string Bucket { get; } = bucket;

    public IReadOnlyList<PolicyTemplate> PolicyTemplates { get; } =
    [
        new("Public read (whole bucket)", b => Core.Buckets.PolicyTemplates.PublicRead(b)),
        new("Public read (public/ folder only)", b => Core.Buckets.PolicyTemplates.PublicRead(b, "public/")),
        new("Public list + read", Core.Buckets.PolicyTemplates.PublicListAndRead),
        new("Deny non-HTTPS requests", Core.Buckets.PolicyTemplates.DenyInsecureTransport),
    ];

    public static IReadOnlyList<S3CannedACL> CannedAcls => AclService.CannedAcls;

    public ObservableCollection<CorsRuleRow> CorsRules { get; } = [];
    public ObservableCollection<LifecycleRuleRow> LifecycleRules { get; } = [];
    public ObservableCollection<string> BucketGrants { get; } = [];

    [ObservableProperty] private VersioningState? _versioning;
    [ObservableProperty] private string? _versioningMessage;
    [ObservableProperty] private string _policyText = "";
    [ObservableProperty] private string? _policyError;
    [ObservableProperty] private string? _policyMessage;
    [ObservableProperty] private string? _corsMessage;
    [ObservableProperty] private string? _lifecycleMessage;
    [ObservableProperty] private string? _aclMessage;
    [ObservableProperty] private S3CannedACL? _selectedCannedAcl;
    [ObservableProperty] private string? _savedMessage;

    public string VersioningText => Versioning switch
    {
        VersioningState.Enabled => "Enabled — every overwrite and delete keeps the previous version.",
        VersioningState.Suspended => "Suspended — existing versions are kept, new writes don't create versions.",
        VersioningState.Off => "Off — overwrites and deletes are permanent.",
        _ => "",
    };

    partial void OnVersioningChanged(VersioningState? value) => OnPropertyChanged(nameof(VersioningText));

    partial void OnPolicyTextChanged(string value)
    {
        PolicyError = null;
        if (value.Trim().Length == 0) return;
        try { BucketPolicyExtensions.ValidatePolicyJson(value); }
        catch (ArgumentException e) { PolicyError = e.Message; }
    }

    public async Task LoadAsync()
    {
        var report = session.CapabilitiesFor(Bucket);
        await Task.WhenAll(
            Section(Capability.Versioning, report, m => VersioningMessage = m, async () => Versioning = await session.Buckets.GetVersioningAsync(Bucket)),
            Section(Capability.BucketPolicy, report, m => PolicyMessage = m, async () => PolicyText = Pretty(await session.Buckets.GetPolicyAsync(Bucket)) ?? ""),
            Section(Capability.Cors, report, m => CorsMessage = m, async () =>
            {
                CorsRules.Clear();
                foreach (var rule in await session.Buckets.GetCorsAsync(Bucket)) CorsRules.Add(CorsRuleRow.From(rule));
            }),
            Section(Capability.Lifecycle, report, m => LifecycleMessage = m, async () =>
            {
                LifecycleRules.Clear();
                foreach (var rule in await session.Buckets.GetLifecycleAsync(Bucket)) LifecycleRules.Add(LifecycleRuleRow.From(rule));
            }),
            Section(Capability.BucketAcl, report, m => AclMessage = m, async () =>
            {
                var acl = await session.Acls.GetBucketAclAsync(Bucket);
                BucketGrants.Clear();
                foreach (var g in acl.Grants) BucketGrants.Add($"{g.GranteeLabel}: {g.Permission}");
            }));
    }

    private async Task Section(Capability capability, CapabilityReport? report, Action<string?> setMessage, Func<Task> load)
    {
        setMessage(null);
        if (!CapabilityReport.Allows(report, capability))
        {
            setMessage($"This storage provider doesn't support {capability}.");
            return;
        }
        try { await load(); }
        catch (FeatureNotSupportedException e) { session.MarkUnsupported(Bucket, e); setMessage(e.Message); }
        catch (Exception e) { setMessage(Describe(e)); }
    }

    /// <summary>Saves one section; "not supported" errors are remembered so the feature is greyed out next time.</summary>
    private async Task Save(Action<string?> setMessage, Func<Task> save, string done)
    {
        SavedMessage = null;
        setMessage(null);
        try
        {
            await save();
            SavedMessage = done;
        }
        catch (FeatureNotSupportedException e) { session.MarkUnsupported(Bucket, e); setMessage(e.Message); }
        catch (Exception e) { setMessage(Describe(e)); }
    }

    private static string? Pretty(string? json)
    {
        if (json == null) return null;
        try { return JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement, new JsonSerializerOptions { WriteIndented = true }); }
        catch (JsonException) { return json; }
    }

    // ---------- versioning ----------

    [RelayCommand]
    private Task EnableVersioning() => Save(m => VersioningMessage = m, async () =>
    {
        await session.Buckets.SetVersioningAsync(Bucket, enabled: true);
        Versioning = await session.Buckets.GetVersioningAsync(Bucket);
    }, "Versioning enabled.");

    [RelayCommand]
    private async Task SuspendVersioning()
    {
        if (!await services.Dialogs.ConfirmAsync("Suspend versioning", "New overwrites and deletes won't keep history any more. Existing versions are kept.", "Suspend"))
            return;
        await Save(m => VersioningMessage = m, async () =>
        {
            await session.Buckets.SetVersioningAsync(Bucket, enabled: false);
            Versioning = await session.Buckets.GetVersioningAsync(Bucket);
        }, "Versioning suspended.");
    }

    // ---------- policy ----------

    [RelayCommand]
    private void ApplyTemplate(PolicyTemplate? template)
    {
        if (template != null) PolicyText = template.Build(Bucket);
    }

    [RelayCommand]
    private Task SavePolicy()
    {
        if (PolicyText.Trim().Length == 0) return DeletePolicy();
        return Save(m => PolicyMessage = m, () => session.Buckets.PutPolicyAsync(Bucket, PolicyText), "Bucket policy saved.");
    }

    [RelayCommand]
    private async Task DeletePolicy()
    {
        if (!await services.Dialogs.ConfirmAsync("Remove policy", "Remove this bucket's policy? Anything it allowed (e.g. public access) stops working.", "Remove", destructive: true))
            return;
        await Save(m => PolicyMessage = m, async () => { await session.Buckets.DeletePolicyAsync(Bucket); PolicyText = ""; }, "Bucket policy removed.");
    }

    // ---------- CORS ----------

    [RelayCommand] private void AddCorsRule() => CorsRules.Add(new CorsRuleRow());
    [RelayCommand] private void RemoveCorsRule(CorsRuleRow row) => CorsRules.Remove(row);

    [RelayCommand]
    private Task SaveCors() => Save(m => CorsMessage = m,
        () => session.Buckets.PutCorsAsync(Bucket, CorsRules.Select(r => r.ToModel()).Where(r => r.AllowedOrigins.Count > 0).ToList()),
        "CORS rules saved.");

    // ---------- lifecycle ----------

    [RelayCommand]
    private void AddLifecycleRule() => LifecycleRules.Add(new LifecycleRuleRow { Id = $"rule-{LifecycleRules.Count + 1}", ExpirationDays = 30 });

    [RelayCommand] private void RemoveLifecycleRule(LifecycleRuleRow row) => LifecycleRules.Remove(row);

    [RelayCommand]
    private Task SaveLifecycle()
    {
        var rules = LifecycleRules.Select(r => r.ToModel()).ToList();
        if (rules.Any(r => r.Id.Length == 0)) { LifecycleMessage = "Every rule needs an ID."; return Task.CompletedTask; }
        if (rules.GroupBy(r => r.Id).Any(g => g.Count() > 1)) { LifecycleMessage = "Rule IDs must be unique."; return Task.CompletedTask; }
        if (rules.Any(r => !r.HasAdvancedSettings && r.ExpirationDays is null && r.NoncurrentVersionExpirationDays is null && r.AbortIncompleteMultipartUploadDays is null))
        {
            LifecycleMessage = "Each rule needs at least one action (expire, expire old versions, or abort uploads).";
            return Task.CompletedTask;
        }
        return Save(m => LifecycleMessage = m, () => session.Buckets.PutLifecycleAsync(Bucket, rules), "Lifecycle rules saved.");
    }

    // ---------- ACL ----------

    [RelayCommand]
    private async Task ApplyBucketAcl()
    {
        if (SelectedCannedAcl is not { } acl) return;
        if (acl != S3CannedACL.Private && !await services.Dialogs.ConfirmAsync("Change bucket ACL",
                $"Set the bucket ACL to {acl.Value}? This may make the bucket listing public.", "Apply", destructive: true))
            return;
        await Save(m => AclMessage = m, async () =>
        {
            await session.Acls.SetBucketCannedAclAsync(Bucket, acl);
            var updated = await session.Acls.GetBucketAclAsync(Bucket);
            BucketGrants.Clear();
            foreach (var g in updated.Grants) BucketGrants.Add($"{g.GranteeLabel}: {g.Permission}");
        }, $"Bucket ACL set to {acl.Value}.");
    }

    [RelayCommand]
    private async Task ApplyAclToFolder()
    {
        if (SelectedCannedAcl is not { } acl) return;
        var prefix = await services.Dialogs.PromptAsync("Apply ACL to objects", $"Folder whose objects should get the {acl.Value} ACL (empty = whole bucket):");
        if (prefix == null) return;
        var count = 0;
        await Save(m => AclMessage = m, async () => count = await session.Acls.SetCannedAclRecursiveAsync(Bucket, Core.Browsing.S3Path.NormalizeFolder(prefix.Trim()), acl),
            $"ACL applied.");
        if (AclMessage == null) SavedMessage = $"{acl.Value} applied to {count} object(s).";
    }
}
