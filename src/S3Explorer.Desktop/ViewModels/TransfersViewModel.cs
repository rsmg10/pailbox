using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Transfers;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed partial class TransferItemViewModel(TransferItem item, TransferQueue queue) : ObservableObject
{
    private long _lastBytes;
    private DateTime _lastSample = DateTime.UtcNow;

    public TransferItem Item { get; } = item;
    public string Name => Item.Name;
    public string Arrow => Item.Direction == TransferDirection.Upload ? "↑" : "↓";
    public string Target => Item.Direction == TransferDirection.Upload ? $"{Item.Bucket}/{Item.Key}" : Item.LocalPath;
    public TransferState State => Item.State;
    public double Percent => Item.Progress * 100;
    public string? Error => Item.Error;
    public bool CanPause => Item.State is TransferState.Queued or TransferState.Running;
    public bool CanResume => Item.State == TransferState.Paused;
    public bool CanCancel => !Item.IsFinished || Item.State == TransferState.Paused;
    public bool CanRetry => Item.State is TransferState.Failed or TransferState.Cancelled;

    [ObservableProperty] private string _speed = "";

    public string BytesText => Item.TotalBytes > 0
        ? $"{Formatting.Bytes(Item.TransferredBytes)} / {Formatting.Bytes(Item.TotalBytes)}"
        : "";

    public string StatusText => Item.State switch
    {
        TransferState.Running => Speed.Length > 0 ? $"{BytesText} · {Speed}" : BytesText,
        TransferState.Failed => $"Failed: {Item.Error}",
        TransferState.Skipped => "Skipped (already there)",
        _ => Item.State.ToString(),
    };

    public void Refresh()
    {
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastSample).TotalSeconds;
        if (Item.State == TransferState.Running && elapsed >= 0.5)
        {
            var rate = (Item.TransferredBytes - _lastBytes) / elapsed;
            Speed = rate > 0 ? $"{Formatting.Bytes((long)rate)}/s" : "";
            _lastBytes = Item.TransferredBytes;
            _lastSample = now;
        }
        else if (Item.State != TransferState.Running)
        {
            Speed = "";
        }
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand] private void Pause() => queue.Pause(Item);
    [RelayCommand] private void Resume() => queue.Resume(Item);
    [RelayCommand] private void Cancel() => queue.Cancel(Item);
    [RelayCommand] private void Retry() => queue.Retry(Item);
}

public sealed partial class TransfersViewModel : ViewModelBase
{
    private readonly IUiDispatcher _dispatcher;
    private readonly Dictionary<Guid, TransferItemViewModel> _byId = [];
    private TransferQueue? _queue;

    public TransfersViewModel(IUiDispatcher dispatcher) => _dispatcher = dispatcher;

    public ObservableCollection<TransferItemViewModel> Items { get; } = [];

    [ObservableProperty] private string _summary = "No transfers";
    [ObservableProperty] private double _overallPercent;
    [ObservableProperty] private bool _hasActive;
    [ObservableProperty] private long _bandwidthLimitKBps;

    /// <summary>Raised on the UI thread when a transfer completes (used to refresh the file list).</summary>
    public event Action<TransferItem>? Completed;

    public void Attach(TransferQueue? queue)
    {
        if (_queue != null)
        {
            _queue.ItemAdded -= OnAdded;
            _queue.ItemUpdated -= OnUpdated;
            _queue.ItemRemoved -= OnRemoved;
        }
        _queue = queue;
        Items.Clear();
        _byId.Clear();
        if (queue == null) { UpdateSummary(); return; }

        BandwidthLimitKBps = queue.Limiter.BytesPerSecond / 1024;
        queue.ItemAdded += OnAdded;
        queue.ItemUpdated += OnUpdated;
        queue.ItemRemoved += OnRemoved;
        foreach (var item in queue.Items) Add(item);
        UpdateSummary();
    }

    partial void OnBandwidthLimitKBpsChanged(long value)
    {
        if (_queue != null) _queue.Limiter.BytesPerSecond = Math.Max(0, value) * 1024;
    }

    private void OnAdded(TransferItem item) => _dispatcher.Post(() => { Add(item); UpdateSummary(); });

    private void OnRemoved(TransferItem item) => _dispatcher.Post(() =>
    {
        if (_byId.Remove(item.Id, out var vm)) Items.Remove(vm);
        UpdateSummary();
    });

    private void OnUpdated(TransferItem item) => _dispatcher.Post(() =>
    {
        if (!_byId.TryGetValue(item.Id, out var vm)) return;
        vm.Refresh();
        UpdateSummary();
        if (item.State == TransferState.Completed) Completed?.Invoke(item);
    });

    private void Add(TransferItem item)
    {
        if (_byId.ContainsKey(item.Id) || _queue == null) return;
        var vm = new TransferItemViewModel(item, _queue);
        _byId[item.Id] = vm;
        Items.Insert(0, vm);
    }

    private void UpdateSummary()
    {
        var items = _byId.Values.Select(v => v.Item).ToList();
        var running = items.Count(i => i.State == TransferState.Running);
        var queued = items.Count(i => i.State == TransferState.Queued);
        var failed = items.Count(i => i.State == TransferState.Failed);
        var done = items.Count(i => i.State is TransferState.Completed or TransferState.Skipped);
        HasActive = running + queued > 0;

        var active = items.Where(i => !i.IsFinished).ToList();
        var total = active.Sum(i => i.TotalBytes);
        OverallPercent = total > 0 ? active.Sum(i => i.TransferredBytes) * 100.0 / total : 0;

        var parts = new List<string>();
        if (running > 0) parts.Add($"{running} running");
        if (queued > 0) parts.Add($"{queued} queued");
        if (failed > 0) parts.Add($"{failed} failed");
        if (done > 0) parts.Add($"{done} done");
        Summary = parts.Count == 0 ? "No transfers" : string.Join(" · ", parts);
    }

    [RelayCommand] private void ClearFinished() => _queue?.ClearFinished();
    [RelayCommand] private void CancelAll() => _queue?.CancelAll();

    [RelayCommand]
    private void RetryFailed()
    {
        foreach (var vm in Items.Where(i => i.CanRetry).ToList()) _queue?.Retry(vm.Item);
    }
}
