using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Sync;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed class SyncActionRow(SyncAction action)
{
    public SyncAction Action { get; } = action;
    public string Kind => Action.Kind switch
    {
        SyncActionKind.Upload => "↑ upload",
        SyncActionKind.Download => "↓ download",
        SyncActionKind.DeleteRemote => "✕ delete in bucket",
        _ => "✕ delete local",
    };
    public string Path => Action.RelativePath;
    public string Reason => Action.Reason;
    public string Size => Formatting.Bytes(Action.Size);
    public bool IsDelete => Action.Kind is SyncActionKind.DeleteLocal or SyncActionKind.DeleteRemote;
}

public sealed partial class SyncViewModel(ConnectionSession session, AppServices services, string bucket, string prefix) : DialogViewModel
{
    private SyncPlan? _plan;

    public override string Title => "Synchronize folder";
    public string Remote => $"s3://{bucket}/{prefix}";
    public IReadOnlyList<SyncDirection> Directions { get; } = Enum.GetValues<SyncDirection>();
    public IReadOnlyList<CompareMode> CompareModes { get; } = Enum.GetValues<CompareMode>();
    public ObservableCollection<SyncActionRow> Actions { get; } = [];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(PlanCommand))] private string _localDirectory = "";
    [ObservableProperty] private SyncDirection _direction = SyncDirection.Upload;
    [ObservableProperty] private CompareMode _compare = CompareMode.SizeAndTime;
    [ObservableProperty] private bool _deleteExtraneous;
    [ObservableProperty] private string? _summary;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand))] private bool _hasPlan;

    partial void OnDirectionChanged(SyncDirection value) => ClearPlan();
    partial void OnCompareChanged(CompareMode value) => ClearPlan();
    partial void OnDeleteExtraneousChanged(bool value) => ClearPlan();
    partial void OnLocalDirectoryChanged(string value) => ClearPlan();

    private void ClearPlan()
    {
        _plan = null;
        HasPlan = false;
        Actions.Clear();
        Summary = null;
    }

    [RelayCommand]
    private async Task Browse()
    {
        if (await services.Dialogs.PickFolderAsync("Local folder to sync") is { } folder) LocalDirectory = folder;
    }

    private bool CanPlan() => LocalDirectory.Trim().Length > 0;

    /// <summary>Dry run: lists what would change, changes nothing.</summary>
    [RelayCommand(CanExecute = nameof(CanPlan))]
    private async Task Plan()
    {
        await RunAsync(async () =>
        {
            if (Direction == SyncDirection.Upload && !Directory.Exists(LocalDirectory))
                throw new DirectoryNotFoundException($"'{LocalDirectory}' doesn't exist.");
            var plan = await new SyncPlanner(session.Client).PlanAsync(
                new SyncRequest(LocalDirectory.Trim(), bucket, prefix, Direction, DeleteExtraneous, Compare));
            _plan = plan;
            Actions.Clear();
            foreach (var action in plan.Actions) Actions.Add(new SyncActionRow(action));
            HasPlan = plan.Actions.Count > 0;
            var deletes = plan.Actions.Count(a => a.Kind is SyncActionKind.DeleteLocal or SyncActionKind.DeleteRemote);
            Summary = plan.Actions.Count == 0
                ? "Already in sync — nothing to do."
                : $"{plan.Actions.Count - deletes} file(s) to transfer ({Formatting.Bytes(plan.BytesToTransfer)}), {deletes} to delete.";
        });
    }

    private bool CanRun() => HasPlan;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Run()
    {
        if (_plan == null) return;
        var deletes = _plan.Actions.Count(a => a.Kind is SyncActionKind.DeleteLocal or SyncActionKind.DeleteRemote);
        if (deletes > 0 && !await services.Dialogs.ConfirmAsync("Delete files?",
                $"This sync deletes {deletes} file(s) {(Direction == SyncDirection.Upload ? "from the bucket" : "from your computer")}. Continue?",
                "Sync and delete", destructive: true))
            return;

        await RunAsync(async () =>
        {
            Summary = "Syncing… progress is shown in the transfers panel.";
            var result = await new SyncRunner(session.Client, session.Transfers).RunAsync(_plan);
            Summary = result.Failed == 0
                ? $"Done: {result.Transferred} transferred, {result.Deleted} deleted."
                : $"Finished with {result.Failed} failure(s): {string.Join("; ", result.Errors.Take(3))}";
            HasPlan = false;
        });
    }
}
