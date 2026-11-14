using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3Explorer.Core.Capabilities;

/// <summary>Probe results saved per profile + bucket, so the UI knows what to enable without re-probing.</summary>
public sealed class CapabilityCache(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _lock = new();

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(Connections.ProfileStore.DefaultPath)!, "capabilities.json");

    public CapabilityReport? Find(string profile, string bucket)
    {
        lock (_lock) return Load().GetValueOrDefault(Key(profile, bucket));
    }

    public void Save(string profile, CapabilityReport report)
    {
        lock (_lock)
        {
            var all = Load();
            all[Key(profile, report.Bucket)] = report;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(all, Json));
        }
    }

    /// <summary>Records that a feature turned out to be unsupported when actually used (e.g. a read-only probe said OK).</summary>
    public void MarkUnsupported(string profile, string bucket, Capability capability, string detail)
    {
        lock (_lock)
        {
            var report = Find(profile, bucket) ?? new CapabilityReport(bucket, DateTimeOffset.UtcNow, []);
            var results = report.Results.Where(r => r.Capability != capability)
                .Append(new CapabilityResult(capability, CapabilityStatus.Unsupported, detail)).ToList();
            Save(profile, report with { Results = results });
        }
    }

    private Dictionary<string, CapabilityReport> Load()
    {
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, CapabilityReport>>(File.ReadAllText(path), Json) ?? []; }
        catch (JsonException) { return []; } // a cache — rebuild rather than fail
    }

    private static string Key(string profile, string bucket) => $"{profile}\n{bucket}";
}
