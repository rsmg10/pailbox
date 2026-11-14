using System.Text.Json;
using System.Text.Json.Serialization;

namespace S3Explorer.Core.Connections;

/// <summary>Connection profiles as JSON on disk. Holds no secrets.</summary>
public sealed class ProfileStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath
    {
        get
        {
            var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
                ? xdg
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(configHome, "s3-explorer", "profiles.json");
        }
    }

    public IReadOnlyList<ConnectionProfile> Load()
    {
        if (!File.Exists(path)) return [];
        return JsonSerializer.Deserialize<List<ConnectionProfile>>(File.ReadAllText(path), Json) ?? [];
    }

    public void Save(IEnumerable<ConnectionProfile> profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(profiles.ToList(), Json));
        File.Move(temp, path, overwrite: true);
    }

    public void Upsert(ConnectionProfile profile) =>
        Save(Load().Where(p => p.Name != profile.Name).Append(profile));

    public ConnectionProfile? Find(string name) => Load().FirstOrDefault(p => p.Name == name);
}
