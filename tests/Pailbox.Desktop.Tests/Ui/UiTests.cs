using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pailbox.Core.Connections;
using Pailbox.Desktop.Services;
using Pailbox.Desktop.Tests.Infrastructure;
using Pailbox.Desktop.ViewModels;
using Pailbox.Desktop.Views;
using Pailbox.Tests.Integration;
using Shouldly;

namespace Pailbox.Desktop.Tests.Ui;

/// <summary>
/// Renders the real windows headlessly against MinIO and saves screenshots to
/// bin/.../screenshots (or $PAILBOX_SCREENSHOTS) for review.
/// </summary>
[Collection(MinioCollection.Name)]
public sealed class UiTests(MinioFixture minio) : IDisposable
{
    private readonly TestApp _app = new(new AvaloniaDispatcher());

    private static string Screenshot(TopLevel window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("PAILBOX_SCREENSHOTS") ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".png");
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()!.Save(path);
        return path;
    }

    private static async Task Settle(Func<bool>? until = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        do
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        } while (until != null && !until() && DateTime.UtcNow < deadline);
        if (until != null) until().ShouldBeTrue("UI didn't reach the expected state");
    }

    private async Task<(MainWindow Window, MainWindowViewModel Vm, string Bucket)> OpenMainAsync()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "courses/");
        await minio.PutAsync(bucket, "courses/arabic-101/lesson-1.mp4", new string('v', 4096));
        await minio.PutAsync(bucket, "images/logo.png", "png");
        await minio.PutAsync(bucket, "README.md", "# Media bucket");
        await minio.PutAsync(bucket, "report-2026.pdf", new string('p', 250_000));
        _app.AddProfile(minio.Profile with { Name = "local-minio", PublicBaseUrl = new Uri("https://cdn.example.ly/") }, minio.SecretKey);
        _app.AddProfile(new ConnectionProfile("production", new Uri("https://s3.elasticstorage.example"), "AKIA"), "x");

        var vm = new MainWindowViewModel(_app.Services);
        var window = new MainWindow { DataContext = vm, Width = 1320, Height = 820 };
        window.Show();
        vm.SelectedProfile = vm.Profiles.Single(p => p.Name == "local-minio");
        await Settle(() => vm.IsConnected);
        vm.SelectedBucket = vm.Buckets.Single(b => b.Name == bucket);
        await Settle(() => vm.Browser?.VisibleEntries.Count == 4);
        return (window, vm, bucket);
    }

    [AvaloniaFact]
    public async Task Empty_state_offers_to_add_or_import_a_connection()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel(_app.Services), Width = 1100, Height = 700 };
        window.Show();
        await Settle();

        window.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ShouldContain("New connection");
        Screenshot(window, "01-empty-state");
    }

    [AvaloniaFact]
    public async Task Main_window_lists_buckets_and_files()
    {
        var (window, vm, bucket) = await OpenMainAsync();

        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "Grid");
        grid.ItemsSource.Cast<EntryViewModel>().Select(e => e.Name).ShouldBe(["courses", "images", "README.md", "report-2026.pdf"]);
        window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "BucketList").SelectedItem.ShouldNotBeNull();
        Screenshot(window, "02-browser");

        // Double-click a folder → navigates and updates the breadcrumbs
        await vm.Browser!.OpenCommand.ExecuteAsync(vm.Browser.VisibleEntries[0]);
        await Settle(() => vm.Browser.Prefix == "courses/");
        window.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ShouldContain("courses");
        Screenshot(window, "03-browser-subfolder");
        bucket.ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    public async Task Inspector_panel_shows_object_details()
    {
        var (window, vm, _) = await OpenMainAsync();
        var readme = vm.Browser!.VisibleEntries.Single(e => e.Name == "README.md");
        vm.Browser.SelectedEntry = readme;

        await vm.Browser.ShowInspectorCommand.ExecuteAsync(readme);
        await Settle(() => vm.Browser.Inspector?.Properties != null);

        window.GetVisualDescendants().OfType<InspectorView>().ShouldHaveSingleItem();
        vm.Browser.Inspector!.PublicUrl.ShouldBe("https://cdn.example.ly/README.md");
        Screenshot(window, "04-inspector-general");

        var tabs = window.GetVisualDescendants().OfType<InspectorView>().Single().GetVisualDescendants().OfType<TabControl>().Single();
        tabs.SelectedIndex = 3; // Permissions: MinIO has no ACLs → explained
        await Settle();
        Screenshot(window, "05-inspector-permissions");
        tabs.SelectedIndex = 1;
        await Settle();
        Screenshot(window, "06-inspector-metadata");
    }

    [AvaloniaFact]
    public async Task Selecting_a_file_in_the_grid_then_clicking_Info_opens_the_inspector()
    {
        var (window, vm, _) = await OpenMainAsync();
        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "Grid");

        grid.SelectedItem = vm.Browser!.VisibleEntries.Single(e => e.Name == "README.md");
        await Settle();
        var info = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "ℹ Info");
        info.Command!.CanExecute(info.CommandParameter).ShouldBeTrue();
        info.Command.Execute(info.CommandParameter);
        await Settle(() => vm.Browser.Inspector?.Properties != null);

        window.GetVisualDescendants().OfType<InspectorView>().ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    public async Task Clicking_Info_on_a_folder_opens_folder_permissions()
    {
        var (window, vm, bucket) = await OpenMainAsync();
        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "Grid");

        grid.SelectedItem = vm.Browser!.VisibleEntries.Single(e => e.Name == "courses");
        await Settle();
        var info = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "ℹ Info");
        info.Command!.Execute(info.CommandParameter);
        await Settle(() => vm.Browser.BulkAcl != null);

        vm.Browser.Inspector.ShouldBeNull();
        vm.Browser.BulkAcl!.Title.ShouldBe("courses/");
        vm.Browser.BulkAcl.Summary.ShouldBe($"1 folder in {bucket}");
        window.GetVisualDescendants().OfType<BulkAclView>().ShouldHaveSingleItem();
        Screenshot(window, "04b-folder-permissions");

        // MinIO has no object ACLs: applying reports that instead of failing silently.
        vm.Browser.BulkAcl.SelectedCannedAcl = Amazon.S3.S3CannedACL.PublicRead;
        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        await vm.Browser.BulkAcl.ApplyCommand.ExecuteAsync(null);
        vm.Browser.BulkAcl.ErrorMessage.ShouldNotBeNullOrEmpty();
    }

    [AvaloniaFact]
    public async Task Selecting_several_items_then_clicking_Info_opens_one_panel_for_all_of_them()
    {
        var (window, vm, bucket) = await OpenMainAsync();
        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "Grid");

        foreach (var name in new[] { "images", "README.md", "report-2026.pdf" })
            grid.SelectedItems.Add(vm.Browser!.VisibleEntries.Single(e => e.Name == name));
        await Settle();
        var info = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "ℹ Info");
        info.Command!.Execute(info.CommandParameter);
        await Settle(() => vm.Browser!.BulkAcl != null);

        vm.Browser!.Inspector.ShouldBeNull();
        vm.Browser.BulkAcl!.Title.ShouldBe("3 items selected");
        vm.Browser.BulkAcl.Summary.ShouldBe($"2 files and 1 folder in {bucket}");
        vm.Browser.BulkAcl.Keys.ShouldBe(["images/", "README.md", "report-2026.pdf"], ignoreOrder: true);
        Screenshot(window, "04c-multi-permissions");

        // Narrowing the selection back to one file swaps in the normal inspector.
        grid.SelectedItems.Clear();
        grid.SelectedItem = vm.Browser.VisibleEntries.Single(e => e.Name == "README.md");
        await Settle(() => vm.Browser.Inspector?.Properties != null);
        vm.Browser.BulkAcl.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Typing_in_the_filter_box_narrows_the_list()
    {
        var (window, vm, _) = await OpenMainAsync();
        var filter = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Filter");

        filter.Focus();
        window.KeyTextInput("rep");
        await Settle(() => vm.Browser!.VisibleEntries.Count == 1);

        vm.Browser!.VisibleEntries.Single().Name.ShouldBe("report-2026.pdf");
    }

    [AvaloniaFact]
    public async Task Transfers_panel_shows_progress()
    {
        var (window, vm, bucket) = await OpenMainAsync();
        vm.Session!.Transfers.Limiter.BytesPerSecond = 200_000;
        var file = Path.Combine(_app.LocalDir("up"), "lecture.mp4");
        await File.WriteAllBytesAsync(file, new byte[1_200_000]);

        vm.Browser!.UploadPaths([file]);
        await Settle(() => vm.Transfers.Items.Any(i => i.Percent > 10));
        Screenshot(window, "07-transfer-running");

        vm.Session.Transfers.Limiter.BytesPerSecond = 0;
        await Settle(() => vm.Transfers.Summary == "1 done");
        await Settle(() => vm.Browser.VisibleEntries.Any(e => e.Name == "lecture.mp4"));
        (await minio.KeysAsync(bucket)).ShouldContain("lecture.mp4");
    }

    [AvaloniaFact]
    public async Task Dialog_windows_render()
    {
        var (window, vm, bucket) = await OpenMainAsync();
        var session = vm.Session!;

        var editor = new ProfileEditorViewModel(_app.Services, _app.Services.Profiles.Find("local-minio"));
        await editor.TestConnectionCommand.ExecuteAsync(null);
        editor.ProbeBucket = bucket;
        await editor.ProbeCommand.ExecuteAsync(null);
        await ShowDialog(editor, "08-profile-editor");

        var settings = new BucketSettingsViewModel(session, _app.Services, bucket);
        await settings.LoadAsync();
        settings.ApplyTemplateCommand.Execute(settings.PolicyTemplates[1]);
        await ShowDialog(settings, "09-bucket-settings-policy");

        var presign = new PresignViewModel(session, _app.Services, bucket, "report-2026.pdf") { DownloadFileName = "تقرير 2026.pdf" };
        await presign.GenerateCommand.ExecuteAsync(null);
        await ShowDialog(presign, "10-presign");

        var local = _app.LocalDir("sync");
        File.WriteAllText(Path.Combine(local, "new.txt"), "n");
        var sync = new SyncViewModel(session, _app.Services, bucket, "") { LocalDirectory = local, DeleteExtraneous = true };
        await sync.PlanCommand.ExecuteAsync(null);
        await ShowDialog(sync, "11-sync-preview");

        await ShowDialog(new ImportProfilesViewModel(_app.Services, [
            new(new ConnectionProfile("aws-default", new Uri("https://s3.eu-west-1.amazonaws.com"), "A"), "S", "AWS CLI"),
            new(new ConnectionProfile("rclone-r2", new Uri("https://acct.r2.cloudflarestorage.com"), "B"), "S", "rclone"),
        ]), "12-import");
    }

    [AvaloniaFact]
    public async Task Message_window_prompt_returns_the_typed_text()
    {
        var owner = new Window { Width = 600, Height = 400 };
        owner.Show();
        var prompt = new MessageWindow("New folder", "Folder name:", "OK", false, prompt: "");
        var result = prompt.ShowDialog<string?>(owner);
        await Settle();
        Screenshot(prompt, "13-prompt");

        prompt.KeyTextInput("lessons");
        prompt.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Settle(() => result.IsCompleted);
        (await result).ShouldBe("lessons");
    }

    private async Task ShowDialog(DialogViewModel dialog, string name)
    {
        var window = DialogService.CreateWindow(dialog);
        window.DataContext = dialog;
        window.Show();
        await Settle();
        window.GetLogicalDescendants().ShouldNotBeEmpty();
        Screenshot(window, name);
        window.Close();
    }

    public void Dispose() => _app.Dispose();
}
