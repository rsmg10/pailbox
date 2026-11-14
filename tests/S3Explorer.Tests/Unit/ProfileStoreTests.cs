using S3Explorer.Core.Connections;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class ProfileStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"s3x-{Guid.NewGuid():N}", "profiles.json");

    [Fact]
    public void Missing_file_means_no_profiles() =>
        new ProfileStore(_path).Load().ShouldBeEmpty();

    [Fact]
    public void Saved_profiles_round_trip()
    {
        var profile = new ConnectionProfile("alaan", new Uri("https://s3.example.ly"), "AKIA123",
            Region: "ly-1", Addressing: AddressingStyle.PathStyle, PublicBaseUrl: new Uri("https://cdn.example.ly"));

        new ProfileStore(_path).Save([profile]);
        var loaded = new ProfileStore(_path).Load();

        loaded.ShouldHaveSingleItem().ShouldBe(profile);
    }

    [Fact]
    public void Upsert_replaces_a_profile_with_the_same_name()
    {
        var store = new ProfileStore(_path);
        store.Upsert(new ConnectionProfile("dev", new Uri("http://localhost:9000"), "old"));
        store.Upsert(new ConnectionProfile("dev", new Uri("http://localhost:9000"), "new"));

        store.Load().ShouldHaveSingleItem().AccessKeyId.ShouldBe("new");
    }

    public void Dispose()
    {
        var dir = Path.GetDirectoryName(_path)!;
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}
