using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;

// Minimal dev CLI over S3Explorer.Core until the desktop app exists.
// Secrets come from S3X_SECRET_KEY for now; OS keyring storage comes with the desktop app.

var store = new ProfileStore(ProfileStore.DefaultPath);

return args switch
{
    ["profile", "list"] => ListProfiles(),
    ["profile", "add", var name, .. var rest] => AddProfile(name, rest),
    ["probe", var profileName, var bucket] => await Probe(profileName, bucket),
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

async Task<int> Probe(string profileName, string bucket)
{
    if (store.Find(profileName) is not { } profile)
    {
        Console.Error.WriteLine($"No profile named '{profileName}'. Add one with: s3x profile add ...");
        return 1;
    }
    if (Environment.GetEnvironmentVariable("S3X_SECRET_KEY") is not { Length: > 0 } secret)
    {
        Console.Error.WriteLine("Set S3X_SECRET_KEY to the profile's secret key.");
        return 1;
    }

    using var client = S3ClientFactory.Create(profile, secret);
    var report = await new CapabilityProbe(client).RunAsync(bucket);

    Console.WriteLine($"{profile.Name} ({profile.Endpoint}) bucket '{bucket}'");
    foreach (var result in report.Results)
        Console.WriteLine($"  {result.Capability,-16} {result.Status,-12} {result.Detail}");
    return 0;
}

int Usage()
{
    Console.Error.WriteLine("""
        usage:
          s3x profile list
          s3x profile add <name> --endpoint <url> --access-key <key> [--region <r>] [--virtual-hosted] [--public-url <url>]
          s3x probe <profile> <bucket>          (secret key in S3X_SECRET_KEY)
        """);
    return 2;
}
