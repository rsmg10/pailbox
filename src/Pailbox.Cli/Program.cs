using Pailbox.Core.Capabilities;
using Pailbox.Core.Connections;
using Pailbox.Core.Permissions;

// Small CLI over Pailbox.Core, sharing the desktop app's connections and secret store.
// PAILBOX_SECRET_KEY overrides the stored secret (handy in CI).

var store = new ProfileStore(ProfileStore.DefaultPath);
var secrets = Pailbox.Core.Credentials.SecretStores.CreateDefault(Path.GetDirectoryName(ProfileStore.DefaultPath)!);

return args switch
{
    ["profile", "list"] => ListProfiles(),
    ["profile", "add", var name, .. var rest] => AddProfile(name, rest),
    ["probe", var profileName, var bucket, .. var flags] => await Probe(profileName, bucket, flags.Contains("--write-checks")),
    ["ls", var profileName, var path] => await List(profileName, path),
    ["presign", var profileName, var path, .. var rest] => await Presign(profileName, path, rest),
    ["acl", "get", var profileName, var path] => await Guarded(() => AclGet(profileName, path)),
    ["acl", "set", var profileName, var path, var canned, .. var rest] => await Guarded(() => AclSet(profileName, path, canned, rest)),
    _ => Usage(),
};

int ListProfiles()
{
    foreach (var p in store.Load())
        Console.WriteLine($"{p.Name,-16} {p.Endpoint,-40} {p.Addressing,-14} {p.Region}");
    return 0;
}

int AddProfile(string name, string[] options)
{
    string? Option(string flag) => options.SkipWhile(o => o != flag).Skip(1).FirstOrDefault();

    if (Option("--endpoint") is not { } endpoint || Option("--access-key") is not { } accessKey) return Usage();
    if (Environment.GetEnvironmentVariable("PAILBOX_SECRET_KEY") is { Length: > 0 } secretKey) secrets.Set(name, secretKey);
    store.Upsert(new ConnectionProfile(
        name,
        new Uri(endpoint),
        accessKey,
        Region: Option("--region") ?? "us-east-1",
        Addressing: options.Contains("--virtual-hosted") ? AddressingStyle.VirtualHosted : AddressingStyle.PathStyle,
        PublicBaseUrl: Option("--public-url") is { } publicUrl ? new Uri(publicUrl) : null));
    Console.WriteLine($"Saved profile '{name}' to {ProfileStore.DefaultPath}");
    return 0;
}

(Amazon.S3.IAmazonS3? Client, ConnectionProfile? Profile) Connect(string profileName)
{
    if (store.Find(profileName) is not { } profile)
    {
        Console.Error.WriteLine($"No profile named '{profileName}'. Add one with: pail profile add ...");
        return (null, null);
    }
    var secret = Environment.GetEnvironmentVariable("PAILBOX_SECRET_KEY") is { Length: > 0 } env ? env : secrets.Get(profileName);
    if (secret == null)
    {
        Console.Error.WriteLine($"No secret key stored for '{profileName}'. Set PAILBOX_SECRET_KEY or save it in the desktop app.");
        return (null, null);
    }
    return (S3ClientFactory.Create(profile, secret), profile);
}

async Task<int> Probe(string profileName, string bucket, bool writeChecks)
{
    var (client, profile) = Connect(profileName);
    if (client == null) return 1;
    using var _ = client;
    var report = await new CapabilityProbe(client, new ProbeOptions { TestBucketWrites = writeChecks }).RunAsync(bucket);
    new CapabilityCache(CapabilityCache.DefaultPath).Save(profileName, report);

    Console.WriteLine($"{profile!.Name} ({profile.Endpoint}) bucket '{bucket}'");
    foreach (var result in report.Results)
        Console.WriteLine($"  {result.Capability,-16} {result.Status,-12} {result.Detail}");
    return 0;
}

async Task<int> List(string profileName, string path)
{
    var (client, _) = Connect(profileName);
    if (client == null) return 1;
    using var _c = client;
    var browser = new Pailbox.Core.Browsing.ObjectBrowser(client);
    if (path is "" or "/")
    {
        foreach (var b in await browser.ListBucketsAsync()) Console.WriteLine($"{b.CreationDate:yyyy-MM-dd HH:mm}  {b.Name}/");
        return 0;
    }
    var (bucket, prefix) = SplitPath(path);
    string? token = null;
    do
    {
        var page = await browser.ListAsync(bucket, prefix, token);
        foreach (var e in page.Entries)
            Console.WriteLine(e.IsFolder ? $"{"",16}  {"DIR",10}  {e.Name}/" : $"{e.LastModified:yyyy-MM-dd HH:mm}  {e.Size,10}  {e.Name}");
        token = page.NextToken;
    } while (token != null);
    return 0;
}

async Task<int> Presign(string profileName, string path, string[] options)
{
    var (client, _) = Connect(profileName);
    if (client == null) return 1;
    using var _c = client;
    var (bucket, key) = SplitPath(path);
    var hours = options.SkipWhile(o => o != "--hours").Skip(1).FirstOrDefault() is { } h ? double.Parse(h, System.Globalization.CultureInfo.InvariantCulture) : 1;
    var verb = options.Contains("--put") ? Amazon.S3.HttpVerb.PUT : Amazon.S3.HttpVerb.GET;
    Console.WriteLine(await new Pailbox.Core.Sharing.Presigner(client).CreateUrlAsync(bucket, key, TimeSpan.FromHours(hours), verb));
    return 0;
}

async Task<int> AclGet(string profileName, string path)
{
    var (client, _) = Connect(profileName);
    if (client == null) return 1;
    using var _c = client;
    var (bucket, key) = SplitPath(path);
    if (key.EndsWith('/'))
    {
        Console.Error.WriteLine("Folders have no ACL of their own; give an object key, or a bare bucket name for the bucket ACL.");
        return 2;
    }
    var acls = new AclService(client);
    var acl = key == "" ? await acls.GetBucketAclAsync(bucket) : await acls.GetObjectAclAsync(bucket, key);

    Console.WriteLine($"{(key == "" ? "bucket" : "object")}  {bucket}/{key}");
    Console.WriteLine($"owner   {(acl.OwnerName is { Length: > 0 } n ? $"{n} ({acl.OwnerId})" : acl.OwnerId)}");
    Console.WriteLine($"public  {(acl.IsPublicRead ? "yes (everyone can read)" : "no")}");
    foreach (var g in acl.Grants)
        Console.WriteLine($"  {g.Permission,-12} {g.GranteeLabel}");
    return 0;
}

async Task<int> AclSet(string profileName, string path, string cannedName, string[] options)
{
    if (!AclService.TryParseCanned(cannedName, out var canned))
    {
        Console.Error.WriteLine($"Unknown ACL '{cannedName}'. Use one of: {string.Join(", ", AclService.CannedAcls.Select(a => a.Value))}");
        return 2;
    }
    var (client, _) = Connect(profileName);
    if (client == null) return 1;
    using var _c = client;
    var (bucket, key) = SplitPath(path);
    var acls = new AclService(client);
    var recursive = options.Contains("--recursive") || options.Contains("-r");

    if (recursive)
    {
        // Prefix may be "" (whole bucket), a folder ("a/b/") or any key prefix.
        var changed = await acls.SetCannedAclRecursiveAsync(bucket, key, canned!,
            new Progress<int>(n => { if (n % 100 == 0) Console.Error.Write($"\r{n} objects..."); }));
        Console.Error.Write("\r");
        Console.WriteLine($"Set {canned!.Value} on {changed} object(s) under {bucket}/{key}");
        return 0;
    }
    if (key.EndsWith('/'))
    {
        Console.Error.WriteLine("That's a folder. Add --recursive to change every object under it.");
        return 2;
    }
    if (key == "")
    {
        await acls.SetBucketCannedAclAsync(bucket, canned!);
        Console.WriteLine($"Set bucket ACL of {bucket} to {canned!.Value} (existing objects keep their own ACLs; use --recursive for those)");
        return 0;
    }
    await acls.SetObjectCannedAclAsync(bucket, key, canned!);
    Console.WriteLine($"Set {canned!.Value} on {bucket}/{key}");
    return 0;
}

static async Task<int> Guarded(Func<Task<int>> command)
{
    try
    {
        return await command();
    }
    catch (FeatureNotSupportedException e)
    {
        Console.Error.WriteLine(e.Message);
        return 3;
    }
    catch (Amazon.S3.AmazonS3Exception e)
    {
        Console.Error.WriteLine($"{(int)e.StatusCode} {e.ErrorCode}: {e.Message}");
        return 1;
    }
}

static (string Bucket, string Key) SplitPath(string path)
{
    path = path.StartsWith("s3://", StringComparison.Ordinal) ? path[5..] : path.TrimStart('/');
    var slash = path.IndexOf('/');
    return slash < 0 ? (path, "") : (path[..slash], path[(slash + 1)..]);
}

int Usage()
{
    Console.Error.WriteLine("""
        usage:
          pail profile list
          pail profile add <name> --endpoint <url> --access-key <key> [--region <r>] [--virtual-hosted] [--public-url <url>]
          pail probe <profile> <bucket> [--write-checks]
          pail ls <profile> [/ | bucket/prefix/]
          pail presign <profile> bucket/key [--hours 24] [--put]
          pail acl get <profile> bucket[/key]
          pail acl set <profile> bucket[/key] <acl> [--recursive]
            <acl>: private | public-read | public-read-write | authenticated-read |
                   bucket-owner-read | bucket-owner-full-control
            bucket alone sets the bucket ACL; bucket/folder/ --recursive sets every object under it
        Secrets come from the system keyring (shared with the desktop app) or PAILBOX_SECRET_KEY.
        """);
    return 2;
}
