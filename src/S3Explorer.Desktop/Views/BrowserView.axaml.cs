using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using S3Explorer.Desktop.ViewModels;

namespace S3Explorer.Desktop.Views;

public partial class BrowserView : UserControl
{
    public BrowserView()
    {
        InitializeComponent();
        Grid.SelectionChanged += (_, _) =>
        {
            if (DataContext is BrowserViewModel vm) vm.SelectedEntries = Grid.SelectedItems.OfType<EntryViewModel>().ToList();
        };
        Grid.DoubleTapped += async (_, e) =>
        {
            if (DataContext is BrowserViewModel vm && (e.Source as Control)?.DataContext is EntryViewModel entry) await vm.OpenCommand.ExecuteAsync(entry);
        };
        Grid.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Grid.AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);
        Grid.AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    // The IDataObject API is deprecated in 11.3 in favour of DataTransfer but still supported; kept until the Avalonia 12 upgrade.
#pragma warning disable CS0618
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var hasFiles = e.Data.Contains(DataFormats.Files);
        e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.IsVisible = hasFiles;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        if (DataContext is not BrowserViewModel vm) return;
        var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        vm.UploadPaths(paths);
    }
#pragma warning restore CS0618

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not BrowserViewModel vm) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Source is TextBox && !(ctrl && e.Key == Key.F)) return; // typing in a text box
        switch (e.Key)
        {
            case Key.F when ctrl: Filter.Focus(); Filter.SelectAll(); break;
            case Key.C when ctrl: vm.CopyCommand.Execute(null); break;
            case Key.X when ctrl: vm.CutCommand.Execute(null); break;
            case Key.V when ctrl: await vm.PasteCommand.ExecuteAsync(null); break;
            case Key.Delete: await vm.DeleteCommand.ExecuteAsync(null); break;
            case Key.F2: await vm.RenameCommand.ExecuteAsync(null); break;
            case Key.Enter: await vm.OpenCommand.ExecuteAsync(null); break;
            case Key.Back: await vm.UpCommand.ExecuteAsync(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
