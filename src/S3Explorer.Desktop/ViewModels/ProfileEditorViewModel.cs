using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

/// <summary>Endpoint presets: {region} is replaced with the profile's region.</summary>
public sealed record ProviderPreset(string Name, string EndpointTemplate, AddressingStyle Addressing, string DefaultRegion);

public sealed class CapabilityRow(CapabilityResult result)
{
    public string Name => result.Capability.ToString();
    public CapabilityStatus Status => result.Status;
    public string Detail => result.Detail ?? "";
    public string Mark => result.Status switch
    {
        CapabilityStatus.Supported => "✔",
        CapabilityStatus.Unsupported => "✖",
        CapabilityStatus.Denied => "🔒",
        CapabilityStatus.Skipped => "–",
        _ => "⚠",
    };
}

public sealed partial class ProfileEditorViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly ConnectionProfile? _original;

    public ProfileEditorViewModel(AppServices services, ConnectionProfile? existing = null)
    {
        _services = services;
        _original = existing;
        if (existing != null)
        {
            _name = existing.Name;
            _endpoint = existing.Endpoint.ToString().TrimEnd('/');
            _accessKeyId = existing.AccessKeyId;
            _region = existing.Region;
            _pathStyle = existing.Addressing == AddressingStyle.PathStyle;
            _publicBaseUrl = existing.PublicBaseUrl?.ToString() ?? "";
            _secretKey = services.Secrets.Get(existing.Name) ?? "";
        }
    }

    public override string Title => _original == null ? "New connection" : $"Edit connection — {_original.Name}";
    public bool IsNew => _original == null;

    public IReadOnlyList<ProviderPreset> Presets { get; } =
    [
        new("AWS S3", "https://s3.{region}.amazonaws.com", AddressingStyle.VirtualHosted, "us-east-1"),
        new("MinIO (local)", "http://localhost:9000", AddressingStyle.PathStyle, "us-east-1"),
        new("Cloudflare R2", "https://<account-id>.r2.cloudflarestorage.com", AddressingStyle.PathStyle, "auto"),
        new("Wasabi", "https://s3.{region}.wasabisys.com", AddressingStyle.PathStyle, "us-east-1"),
        new("Backblaze B2", "https://s3.{region}.backblazeb2.com", AddressingStyle.PathStyle, "us-west-004"),
        new("DigitalOcean Spaces", "https://{region}.digitaloceanspaces.com", AddressingStyle.VirtualHosted, "fra1"),
        new("Hetzner Object Storage", "https://{region}.your-objectstorage.com", AddressingStyle.VirtualHosted, "fsn1"),
        new("Other S3-compatible", "https://", AddressingStyle.PathStyle, "us-east-1"),
    ];

    public ObservableCollection<string> Buckets { get; } = [];
    public ObservableCollection<CapabilityRow> ProbeResults { get; } = [];

    [ObservableProperty] private ProviderPreset? _selectedPreset;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _endpoint = "";
    [ObservableProperty] private string _accessKeyId = "";
    [ObservableProperty] private string _secretKey = "";
    [ObservableProperty] private string _region = "us-east-1";
    [ObservableProperty] private bool _pathStyle = true;
    [ObservableProperty] private string _publicBaseUrl = "";
    [ObservableProperty] private string? _testMessage;
    [ObservableProperty] private string? _probeBucket;
    [ObservableProperty] private bool _probeWrites;

    public string SecretStorage => _services.Secrets.IsKeyring
        ? $"The secret key is stored in the {_services.Secrets.Description}."
        : $"⚠ No system keyring found: the secret key is stored in a {_services.Secrets.Description}.";

    partial void OnSelectedPresetChanged(ProviderPreset? value)
    {
        if (value == null) return;
        Region = value.DefaultRegion;
        Endpoint = value.EndpointTemplate.Replace("{region}", Region);
        PathStyle = value.Addressing == AddressingStyle.PathStyle;
        if (Name.Length == 0) Name = value.Name.Split(' ')[0].ToLowerInvariant();
    }

    partial void OnRegionChanged(string? oldValue, string newValue)
    {
        // Keep preset endpoints in step with the region field.
        if (SelectedPreset is { } preset && preset.EndpointTemplate.Contains("{region}") && oldValue != null
            && Endpoint == preset.EndpointTemplate.Replace("{region}", oldValue))
            Endpoint = preset.EndpointTemplate.Replace("{region}", newValue);
    }

    /// <summary>The profile described by the form, or an error message.</summary>
    public (ConnectionProfile? Profile, string? Error) Build()
    {
        if (string.IsNullOrWhiteSpace(Name)) return (null, "Give the connection a name.");
        if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") || endpoint.Host.Contains('<'))
            return (null, "Endpoint must be a full http:// or https:// URL.");
        if (string.IsNullOrWhiteSpace(AccessKeyId)) return (null, "Access key ID is required.");
        if (string.IsNullOrWhiteSpace(SecretKey)) return (null, "Secret access key is required.");
        Uri? publicBase = null;
        if (PublicBaseUrl.Trim().Length > 0 && !Uri.TryCreate(PublicBaseUrl.Trim(), UriKind.Absolute, out publicBase))
            return (null, "Public base URL must be a full URL, e.g. https://cdn.example.com/");
        var name = Name.Trim();
        if (name != _original?.Name && _services.Profiles.Find(name) != null) return (null, $"A connection named \"{name}\" already exists.");
        return (new ConnectionProfile(name, endpoint, AccessKeyId.Trim(), Region.Trim().Length > 0 ? Region.Trim() : "us-east-1",
            PathStyle ? AddressingStyle.PathStyle : AddressingStyle.VirtualHosted, publicBase), null);
    }

    [RelayCommand]
    private async Task TestConnection()
    {
        TestMessage = null;
        var (profile, error) = Build();
        if (profile == null) { ErrorMessage = error; return; }
        await RunAsync(async () =>
        {
            using var client = S3ClientFactory.Create(profile, SecretKey.Trim());
            var buckets = await new Core.Browsing.ObjectBrowser(client).ListBucketsAsync();
            Buckets.Clear();
            foreach (var b in buckets) Buckets.Add(b.Name);
            ProbeBucket ??= Buckets.FirstOrDefault();
            TestMessage = $"✔ Connected — {buckets.Count} bucket(s) visible.";
        });
    }

    /// <summary>Checks what the provider supports on one bucket and remembers it for this connection.</summary>
    [RelayCommand]
    private async Task Probe()
    {
        var (profile, error) = Build();
        if (profile == null) { ErrorMessage = error; return; }
        if (string.IsNullOrWhiteSpace(ProbeBucket)) { ErrorMessage = "Choose (or type) a bucket to check."; return; }
        await RunAsync(async () =>
        {
            using var client = S3ClientFactory.Create(profile, SecretKey.Trim());
            var report = await new CapabilityProbe(client, new ProbeOptions { TestBucketWrites = ProbeWrites }).RunAsync(ProbeBucket.Trim());
            _services.Capabilities.Save(profile.Name, report);
            ProbeResults.Clear();
            foreach (var result in report.Results) ProbeResults.Add(new CapabilityRow(result));
            var unsupported = report.Results.Count(r => r.Status == CapabilityStatus.Unsupported);
            TestMessage = unsupported == 0 ? "✔ Every checked feature works." : $"{unsupported} feature(s) aren't supported and will be hidden for this bucket.";
        });
    }

    [RelayCommand]
    private void Save()
    {
        var (profile, error) = Build();
        if (profile == null) { ErrorMessage = error; return; }

        if (_original != null && _original.Name != profile.Name)
        {
            _services.Profiles.Save(_services.Profiles.Load().Where(p => p.Name != _original.Name));
            _services.Secrets.Delete(_original.Name);
        }
        _services.Secrets.Set(profile.Name, SecretKey.Trim());
        _services.Profiles.Upsert(profile);
        Saved = profile;
        Close(true);
    }

    public ConnectionProfile? Saved { get; private set; }
}
