using S3Explorer.Core.Transfers;
using S3Explorer.Desktop.Services;
using S3Explorer.Desktop.Tests.Infrastructure;
using S3Explorer.Desktop.ViewModels;
using S3Explorer.Tests.Integration;
using Shouldly;

namespace S3Explorer.Desktop.Tests.ViewModels;

[Collection(MinioCollection.Name)]
public sealed class BrowserViewModelTests(MinioFixture minio) : IDisposable
{
    private readonly TestApp _app = new();

    private async Task<(BrowserViewModel Browser, ConnectionSession Session, string Bucket)> OpenAsync(Func<string, Task>? seed = null, bool versioned = false)
    {
        var bucket = versioned ? await minio.CreateVersionedBucketAsync() : await minio.CreateBucketAsync();
        if (seed != null) await seed(bucket);
        var session = new ConnectionSession(minio.Profile, Core.Connections.S3ClientFactory.Create(minio.Profile, minio.SecretKey),
            _app.Services.Capabilities, new AppSettings());
        var browser = new BrowserViewModel(session, _app.Services, bucket);
        await browser.LoadAsync();
        return (browser, session, bucket);
    }

    [Fact]
    public async Task Navigating_into_a_folder_updates_entries_and_breadcrumbs()
    {
        var (browser, _, bucket) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "docs/2026/report.pdf", "pdf");
            await minio.PutAsync(b, "readme.md");
        });

        browser.VisibleEntries.Select(e => e.Name).ShouldBe(["docs", "readme.md"]);
        await browser.OpenCommand.ExecuteAsync(browser.VisibleEntries[0]);
        await browser.OpenCommand.ExecuteAsync(browser.VisibleEntries.Single(e => e.Name == "2026"));

        browser.Prefix.ShouldBe("docs/2026/");
        browser.Breadcrumbs.Select(c => c.Name).ShouldBe([bucket, "docs", "2026"]);
        browser.VisibleEntries.ShouldHaveSingleItem().SizeText.ShouldBe("3 B");

        await browser.UpCommand.ExecuteAsync(null);
        browser.Prefix.ShouldBe("docs/");
    }

    [Fact]
    public async Task Quick_filter_and_recursive_search()
    {
        var (browser, _, _) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "invoice-1.pdf");
            await minio.PutAsync(b, "photo.png");
            await minio.PutAsync(b, "old/invoice-2.pdf");
        });

        browser.FilterText = "INVOICE";
        browser.VisibleEntries.Select(e => e.Name).ShouldBe(["invoice-1.pdf"]);

        await browser.SearchCommand.ExecuteAsync(null);
        browser.IsSearchResults.ShouldBeTrue();
        browser.VisibleEntries.Select(e => e.Key).ShouldBe(["invoice-1.pdf", "old/invoice-2.pdf"], ignoreOrder: true);
    }

    [Fact]
    public async Task New_folder_rename_and_delete_go_through_the_dialogs()
    {
        var (browser, _, bucket) = await OpenAsync(async b => await minio.PutAsync(b, "a.txt"));

        _app.Dialogs.PromptAnswers.Enqueue("reports");
        await browser.NewFolderCommand.ExecuteAsync(null);
        browser.VisibleEntries.Select(e => e.Name).ShouldBe(["reports", "a.txt"]);

        browser.SelectedEntry = browser.VisibleEntries.Single(e => e.Name == "a.txt");
        _app.Dialogs.PromptAnswers.Enqueue("b.txt");
        await browser.RenameCommand.ExecuteAsync(null);
        (await minio.KeysAsync(bucket)).ShouldBe(["b.txt", "reports/"]);

        browser.SelectedEntries = browser.VisibleEntries.ToList();
        _app.Dialogs.ConfirmAnswers.Enqueue(false);
        await browser.DeleteCommand.ExecuteAsync(null);
        (await minio.KeysAsync(bucket)).Count.ShouldBe(2); // cancelled

        browser.SelectedEntries = browser.VisibleEntries.ToList();
        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        await browser.DeleteCommand.ExecuteAsync(null);
        (await minio.KeysAsync(bucket)).ShouldBeEmpty();
        _app.Dialogs.Asked.Last().ShouldContain("can't be undone");
        browser.VisibleEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Copy_paste_into_another_folder_and_back_into_the_same_folder()
    {
        var (browser, _, bucket) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "a.txt", "A");
            await minio.PutAsync(b, "dest/");
        });

        browser.SelectedEntries = [browser.VisibleEntries.Single(e => e.Name == "a.txt")];
        browser.CopyCommand.Execute(null);
        browser.HasClipboard.ShouldBeTrue();
        await browser.PasteCommand.ExecuteAsync(null);      // same folder → "a copy.txt"
        await browser.NavigateCommand.ExecuteAsync("dest/");
        await browser.PasteCommand.ExecuteAsync(null);

        (await minio.KeysAsync(bucket)).ShouldBe(["a copy.txt", "a.txt", "dest/", "dest/a.txt"]);
    }

    [Fact]
    public async Task Cut_paste_moves_and_asks_before_replacing()
    {
        var (browser, _, bucket) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "in/x.txt", "new");
            await minio.PutAsync(b, "out/x.txt", "old");
        });
        await browser.NavigateCommand.ExecuteAsync("in/");
        browser.SelectedEntries = browser.VisibleEntries.ToList();
        browser.CutCommand.Execute(null);
        await browser.NavigateCommand.ExecuteAsync("out/");

        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        await browser.PasteCommand.ExecuteAsync(null);

        (await minio.KeysAsync(bucket)).ShouldBe(["out/x.txt"]);
        (await minio.BodyAsync(bucket, "out/x.txt")).ShouldBe("new");
        browser.HasClipboard.ShouldBeFalse();
    }

    [Fact]
    public async Task Uploading_dropped_files_and_folders_refreshes_the_list()
    {
        var (browser, session, bucket) = await OpenAsync();
        var transfers = new TransfersViewModel(new ImmediateDispatcher());
        transfers.Attach(session.Transfers);
        transfers.Completed += browser.OnTransferCompleted;
        var local = _app.LocalDir("drop");
        File.WriteAllText(Path.Combine(local, "one.txt"), "1");
        Directory.CreateDirectory(Path.Combine(local, "site", "css"));
        File.WriteAllText(Path.Combine(local, "site", "css", "a.css"), "a");

        browser.UploadPaths([Path.Combine(local, "one.txt"), Path.Combine(local, "site")]);
        await session.Transfers.WhenIdleAsync();

        (await minio.KeysAsync(bucket)).ShouldBe(["one.txt", "site/css/a.css"]);
        await Wait.Until(() => browser.VisibleEntries.Count == 2);
        transfers.Summary.ShouldBe("2 done");
    }

    [Fact]
    public async Task Download_selection_including_folders()
    {
        var (browser, session, _) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "a.txt", "A");
            await minio.PutAsync(b, "dir/b.txt", "B");
        });
        var target = _app.LocalDir("downloads");
        browser.SelectedEntries = browser.VisibleEntries.ToList();
        _app.Dialogs.FolderAnswers.Enqueue(target);

        await browser.DownloadCommand.ExecuteAsync(null);
        await session.Transfers.WhenIdleAsync();

        File.ReadAllText(Path.Combine(target, "a.txt")).ShouldBe("A");
        File.ReadAllText(Path.Combine(target, "dir", "b.txt")).ShouldBe("B");
    }

    [Fact]
    public async Task Copy_links_to_the_clipboard()
    {
        var (browser, _, bucket) = await OpenAsync(async b => await minio.PutAsync(b, "a b.txt"));
        browser.SelectedEntry = browser.VisibleEntries[0];

        await browser.CopyS3UriCommand.ExecuteAsync(null);
        _app.Clipboard.Text.ShouldBe($"s3://{bucket}/a b.txt");

        await browser.CopyUrlCommand.ExecuteAsync(null);
        _app.Clipboard.Text.ShouldEndWith($"/{bucket}/a%20b.txt");

        await browser.CopyPublicUrlCommand.ExecuteAsync(null);
        browser.ErrorMessage.ShouldNotBeNull().ShouldContain("custom domain");
    }

    [Fact]
    public async Task Deleted_files_on_a_versioned_bucket_can_be_shown_and_restored()
    {
        var (browser, _, bucket) = await OpenAsync(async b =>
        {
            await minio.PutAsync(b, "keep.txt");
            await minio.PutAsync(b, "gone.txt", "precious");
            await minio.Client.DeleteObjectAsync(b, "gone.txt");
        }, versioned: true);

        browser.ShowDeleted = true;
        await Wait.Until(() => browser.VisibleEntries.Any(e => e.IsDeleted));
        var deleted = browser.VisibleEntries.Single(e => e.IsDeleted);
        deleted.DisplayName.ShouldBe("gone.txt (deleted)");

        await browser.UndeleteCommand.ExecuteAsync(deleted);

        (await minio.BodyAsync(bucket, "gone.txt")).ShouldBe("precious");
        browser.VisibleEntries.ShouldNotContain(e => e.IsDeleted);
    }

    [Fact]
    public async Task Edit_in_external_app_opens_a_local_copy_and_uploads_saves()
    {
        var (browser, _, bucket) = await OpenAsync(async b => await minio.PutAsync(b, "notes.md", "v1"));
        browser.SelectedEntry = browser.VisibleEntries[0];

        await browser.EditExternallyCommand.ExecuteAsync(null);

        var local = _app.Launcher.Opened.ShouldHaveSingleItem();
        File.ReadAllText(local).ShouldBe("v1");
        await File.WriteAllTextAsync(local, "v2");
        await Wait.Until(() => browser.Status.StartsWith("Saved notes.md"));
        (await minio.BodyAsync(bucket, "notes.md")).ShouldBe("v2");
        browser.Dispose();
    }

    [Fact]
    public void Copy_names_keep_the_extension() 
    {
        BrowserViewModel.CopyName("a/report.pdf").ShouldBe("a/report copy.pdf");
        BrowserViewModel.CopyName("a/docs/").ShouldBe("a/docs copy/");
    }

    public void Dispose() => _app.Dispose();
}
