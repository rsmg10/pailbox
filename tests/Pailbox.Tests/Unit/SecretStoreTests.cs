using Pailbox.Core.Credentials;
using Shouldly;

namespace Pailbox.Tests.Unit;

public class SecretStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pailbox-secrets-").FullName;

    [Fact]
    public void File_store_round_trips_and_deletes()
    {
        var store = new FileSecretStore(Path.Combine(_dir, "secrets.json"));

        store.Set("dev", "s3cr3t");
        new FileSecretStore(Path.Combine(_dir, "secrets.json")).Get("dev").ShouldBe("s3cr3t");

        store.Delete("dev");
        store.Get("dev").ShouldBeNull();
    }

    [Fact]
    public void File_store_is_readable_only_by_the_owner()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_dir, "secrets.json");

        new FileSecretStore(path).Set("dev", "s3cr3t");

        File.GetUnixFileMode(path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public void Secret_tool_store_passes_the_secret_on_stdin_never_on_the_command_line()
    {
        if (OperatingSystem.IsWindows()) return;
        // A fake secret-tool that keeps one file per profile and logs its arguments.
        var fake = Path.Combine(_dir, "secret-tool");
        File.WriteAllText(fake, $$"""
            #!/bin/sh
            echo "$@" >> "{{_dir}}/args.log"
            key=$(echo "$@" | sed 's/.*profile //')
            case "$1" in
              store) cat > "{{_dir}}/$key.secret" ;;
              lookup) [ -f "{{_dir}}/$key.secret" ] && cat "{{_dir}}/$key.secret" || exit 1 ;;
              clear) rm -f "{{_dir}}/$key.secret" ;;
            esac
            """);
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var store = new SecretToolSecretStore(fake);

        store.Set("dev", "s3cr3t");
        store.Get("dev").ShouldBe("s3cr3t");
        store.Delete("dev");
        store.Get("dev").ShouldBeNull();

        File.ReadAllText(Path.Combine(_dir, "args.log")).ShouldNotContain("s3cr3t");
    }

    [Fact]
    public void Default_store_for_this_os_round_trips_and_deletes()
    {
        // Windows: DPAPI, macOS: Keychain, Linux: secret-tool or the file. Runs for real on each OS in CI.
        var store = SecretStores.CreateDefault(_dir);
        var profile = $"pailbox-test-{Guid.NewGuid():N}";
        try
        {
            store.Set(profile, "s3cr3t with spaces & symbols");
            SecretStores.CreateDefault(_dir).Get(profile).ShouldBe("s3cr3t with spaces & symbols");
        }
        finally
        {
            store.Delete(profile);
        }
        store.Get(profile).ShouldBeNull();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
