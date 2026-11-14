using Amazon.S3;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Browsing;
using S3Explorer.Core.Sharing;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed record ExpiryOption(string Label, TimeSpan Duration);

public sealed partial class PresignViewModel : DialogViewModel
{
    private readonly ConnectionSession _session;
    private readonly AppServices _services;

    public PresignViewModel(ConnectionSession session, AppServices services, string bucket, string key, bool upload = false)
    {
        _session = session;
        _services = services;
        Bucket = bucket;
        Key = key;
        IsUpload = upload;
        _selectedExpiry = ExpiryOptions[1];
    }

    public override string Title => IsUpload ? "Create upload link" : "Create share link";
    public string Bucket { get; }
    public string Key { get; }
    public string Name => S3Path.Name(Key);

    public IReadOnlyList<ExpiryOption> ExpiryOptions { get; } =
    [
        new("15 minutes", TimeSpan.FromMinutes(15)),
        new("1 hour", TimeSpan.FromHours(1)),
        new("1 day", TimeSpan.FromDays(1)),
        new("3 days", TimeSpan.FromDays(3)),
        new("7 days (maximum)", Presigner.MaxExpiry),
        new("Custom (hours)", TimeSpan.Zero),
    ];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsCustom))] private ExpiryOption _selectedExpiry;
    [ObservableProperty] private double _customHours = 2;
    [ObservableProperty] private bool _isUpload;
    [ObservableProperty] private string _downloadFileName = "";
    [ObservableProperty] private string? _url;
    [ObservableProperty] private string? _expiresText;
    [ObservableProperty] private string? _copiedMessage;

    public bool IsCustom => SelectedExpiry.Duration == TimeSpan.Zero;

    public string Hint => IsUpload
        ? $"Anyone with the link can upload a file to {Key} with an HTTP PUT, e.g.  curl -T file.ext \"<url>\""
        : "Anyone with the link can download the file until it expires — no account needed.";

    public TimeSpan Expiry => IsCustom ? TimeSpan.FromHours(CustomHours) : SelectedExpiry.Duration;

    [RelayCommand]
    private async Task Generate()
    {
        CopiedMessage = null;
        await RunAsync(async () =>
        {
            var expiry = Expiry;
            Url = await _session.Presigner.CreateUrlAsync(Bucket, Key, expiry, IsUpload ? HttpVerb.PUT : HttpVerb.GET,
                IsUpload || string.IsNullOrWhiteSpace(DownloadFileName) ? null : DownloadFileName.Trim());
            ExpiresText = $"Expires {DateTime.Now.Add(expiry):yyyy-MM-dd HH:mm}";
        });
    }

    [RelayCommand]
    private async Task CopyUrl()
    {
        if (Url == null) await Generate();
        if (Url == null) return;
        await _services.Clipboard.SetTextAsync(Url);
        CopiedMessage = "Link copied to the clipboard.";
    }
}
