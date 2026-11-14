using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Browsing;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly AppServices _services;
    private ConnectionSession? _session;

    public MainWindowViewModel(AppServices services)
    {
        _services = services;
        Transfers = new TransfersViewModel(services.Dispatcher);
        Transfers.Completed += item => Browser?.OnTransferCompleted(item);
        ReloadProfiles();
    }

    public ObservableCollection<ConnectionProfile> Profiles { get; } = [];
    public ObservableCollection<BucketInfo> Buckets { get; } = [];
    public TransfersViewModel Transfers { get; }

    [ObservableProperty] private ConnectionProfile? _selectedProfile;
    [ObservableProperty] private BucketInfo? _selectedBucket;
    [ObservableProperty] private BrowserViewModel? _browser;
    [ObservableProperty] private string _status = "Add a connection to get started.";
    [ObservableProperty] private bool _isConnected;

    public string? KeyringWarning => _services.Secrets.IsKeyring
        ? null
        : "No system keyring found — secret keys are kept in a private file. Install libsecret-tools (secret-tool) to use the keyring.";

    public ConnectionSession? Session => _session;

    public void ReloadProfiles(string? select = null)
    {
        var current = select ?? SelectedProfile?.Name ?? _services.Settings.Load().LastProfile;
        var all = _services.Profiles.Load();
        if (current == null && all.Count == 1) current = all[0].Name; // nothing to choose between
        Profiles.Clear();
        foreach (var p in _services.Profiles.Load().OrderBy(p => p.Name)) Profiles.Add(p);
        if (Profiles.Count == 0) Status = "Add a connection to get started.";
        if (current != null && Profiles.FirstOrDefault(p => p.Name == current) is { } match && match != SelectedProfile)
            SelectedProfile = match;
    }

    partial void OnSelectedProfileChanged(ConnectionProfile? value) => _ = ConnectAsync(value);

    partial void OnSelectedBucketChanged(BucketInfo? value) => _ = OpenBucketAsync(value);

    public async Task ConnectAsync(ConnectionProfile? profile)
    {
        Disconnect();
        if (profile == null) return;
        var secret = _services.Secrets.Get(profile.Name);
        if (secret == null)
        {
            ErrorMessage = $"No secret key saved for \"{profile.Name}\". Edit the connection to add it.";
            return;
        }

        var session = new ConnectionSession(profile, S3ClientFactory.Create(profile, secret), _services.Capabilities, _services.Settings.Load());
        var ok = await RunAsync(async () =>
        {
            var buckets = await session.Browser.ListBucketsAsync();
            Buckets.Clear();
            foreach (var b in buckets) Buckets.Add(b);
        });
        if (!ok)
        {
            session.Dispose();
            Status = $"Couldn't connect to {profile.Name}.";
            return;
        }

        _session = session;
        IsConnected = true;
        Transfers.Attach(session.Transfers);
        _services.Settings.Save(_services.Settings.Load() with { LastProfile = profile.Name });
        Status = $"Connected to {profile.Name} ({profile.Endpoint.Host}) — {Buckets.Count} bucket(s)";
        if (Buckets.Count == 1) SelectedBucket = Buckets[0];
    }

    private void Disconnect()
    {
        Browser?.Dispose();
        Browser = null;
        Buckets.Clear();
        Transfers.Attach(null);
        _session?.Dispose();
        _session = null;
        IsConnected = false;
    }

    public async Task OpenBucketAsync(BucketInfo? bucket)
    {
        Browser?.Dispose();
        Browser = null;
        if (bucket == null || _session == null) return;
        var browser = new BrowserViewModel(_session, _services, bucket.Name);
        Browser = browser;
        await browser.LoadAsync();
    }

    // ---------- connections ----------

    [RelayCommand]
    private async Task AddProfile()
    {
        var editor = new ProfileEditorViewModel(_services);
        if (await _services.Dialogs.ShowDialogAsync(editor)) ReloadProfiles(editor.Saved?.Name);
    }

    [RelayCommand]
    private async Task EditProfile()
    {
        if (SelectedProfile is not { } profile) return;
        var editor = new ProfileEditorViewModel(_services, profile);
        if (await _services.Dialogs.ShowDialogAsync(editor))
        {
            SelectedProfile = null;
            ReloadProfiles(editor.Saved?.Name);
        }
    }

    [RelayCommand]
    private async Task DeleteProfile()
    {
        if (SelectedProfile is not { } profile) return;
        if (!await _services.Dialogs.ConfirmAsync("Remove connection", $"Remove \"{profile.Name}\" and its saved secret key? Nothing in the bucket is touched.", "Remove", destructive: true))
            return;
        SelectedProfile = null;
        _services.Profiles.Save(_services.Profiles.Load().Where(p => p.Name != profile.Name));
        _services.Secrets.Delete(profile.Name);
        ReloadProfiles();
    }

    [RelayCommand]
    private async Task ImportProfiles()
    {
        var import = new ImportProfilesViewModel(_services);
        if (await _services.Dialogs.ShowDialogAsync(import))
        {
            ReloadProfiles();
            Status = $"Imported {import.Imported} connection(s).";
        }
    }

    [RelayCommand]
    private Task Reconnect() => ConnectAsync(SelectedProfile);

    // ---------- buckets ----------

    [RelayCommand]
    private async Task CreateBucket()
    {
        if (_session == null) return;
        var name = await _services.Dialogs.PromptAsync("New bucket", "Bucket name (3–63 characters: lowercase letters, digits, dots, hyphens):");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (await RunAsync(() => _session.Buckets.CreateBucketAsync(name, _session.Profile.Region)))
        {
            await RefreshBucketsAsync();
            SelectedBucket = Buckets.FirstOrDefault(b => b.Name == name);
        }
    }

    [RelayCommand]
    private async Task DeleteBucket()
    {
        if (_session == null || SelectedBucket is not { } bucket) return;
        var empty = (await _session.Browser.ListAsync(bucket.Name, "", pageSize: 1)).Entries.Count == 0;
        var message = empty
            ? $"Delete the empty bucket \"{bucket.Name}\"?"
            : $"\"{bucket.Name}\" isn't empty. Delete the bucket AND everything in it, including all versions? This can't be undone.";
        if (!await _services.Dialogs.ConfirmAsync("Delete bucket", message, empty ? "Delete" : "Delete everything", destructive: true)) return;
        if (!empty)
        {
            var typed = await _services.Dialogs.PromptAsync("Confirm", $"Type the bucket name ({bucket.Name}) to confirm:");
            if (typed?.Trim() != bucket.Name) return;
        }
        if (await RunAsync(() => _session.Buckets.DeleteBucketAsync(bucket.Name, force: !empty)))
        {
            SelectedBucket = null;
            await RefreshBucketsAsync();
            Status = $"Deleted bucket {bucket.Name}.";
        }
    }

    /// <summary>Re-lists buckets without reconnecting, so running transfers keep going.</summary>
    [RelayCommand]
    public async Task RefreshBucketsAsync()
    {
        if (_session == null) return;
        var session = _session;
        await RunAsync(async () =>
        {
            var buckets = await session.Browser.ListBucketsAsync();
            Buckets.Clear();
            foreach (var b in buckets) Buckets.Add(b);
        });
    }

    [RelayCommand]
    private async Task BucketSettings()
    {
        if (_session == null || SelectedBucket is not { } bucket) return;
        var settings = new BucketSettingsViewModel(_session, _services, bucket.Name);
        var load = settings.LoadAsync();
        await _services.Dialogs.ShowDialogAsync(settings);
        await load;
        if (Browser != null) await Browser.LoadAsync();
    }

    [RelayCommand]
    private async Task ProbeBucket()
    {
        if (_session == null || SelectedBucket is not { } bucket) return;
        await RunAsync(async () =>
        {
            Status = $"Checking what {_session.Profile.Name} supports on {bucket.Name}…";
            var report = await new CapabilityProbe(_session.Client).RunAsync(bucket.Name);
            _session.SaveCapabilities(report);
            var unsupported = report.Results.Where(r => r.Status == CapabilityStatus.Unsupported).Select(r => r.Capability).ToList();
            Status = unsupported.Count == 0
                ? $"{bucket.Name}: every checked feature works."
                : $"{bucket.Name}: not supported — {string.Join(", ", unsupported)}.";
            if (Browser != null) await Browser.LoadAsync();
        });
    }

    public void Dispose() => Disconnect();
}
