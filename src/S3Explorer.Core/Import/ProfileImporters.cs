using S3Explorer.Core.Connections;

namespace S3Explorer.Core.Import;

public sealed record ImportedProfile(ConnectionProfile Profile, string SecretKey, string Source);

internal static class Ini
{
    /// <summary>Sections → keys → values. Indented lines after "key =" become "key.subkey" (AWS config's nested s3 block).</summary>
    public static Dictionary<string, Dictionary<string, string>> Parse(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        string? parent = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] is '#' or ';') continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = sections[trimmed[1..^1].Trim()] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                parent = null;
                continue;
            }
            if (current is null) continue;
            var eq = trimmed.IndexOf('=');
            if (eq < 0) continue;
            var key = trimmed[..eq].Trim();
            var value = trimmed[(eq + 1)..].Trim();
            var indented = line.Length > 0 && char.IsWhiteSpace(line[0]);
            if (indented && parent != null) { current[$"{parent}.{key}"] = value; continue; }
            parent = value.Length == 0 ? key : null;
            if (value.Length > 0) current[key] = value;
        }
        return sections;
    }

    public static Uri AwsEndpoint(string region) => new($"https://s3.{region}.amazonaws.com");
}

/// <summary>Static-key profiles from ~/.aws/credentials and ~/.aws/config (SSO / role profiles are skipped).</summary>
public static class AwsConfigImporter
{
    public static IReadOnlyList<ImportedProfile> ImportFromDefaultLocation()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var credentials = Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE") ?? Path.Combine(home, ".aws", "credentials");
        var config = Environment.GetEnvironmentVariable("AWS_CONFIG_FILE") ?? Path.Combine(home, ".aws", "config");
        return Parse(File.Exists(credentials) ? File.ReadAllText(credentials) : "", File.Exists(config) ? File.ReadAllText(config) : "");
    }

    public static IReadOnlyList<ImportedProfile> Parse(string credentialsText, string configText)
    {
        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (section, values) in Ini.Parse(configText))
        {
            var name = section.StartsWith("profile ", StringComparison.Ordinal) ? section["profile ".Length..].Trim() : section;
            if (section.StartsWith("sso-session", StringComparison.Ordinal) || section.StartsWith("services", StringComparison.Ordinal)) continue;
            merged[name] = values;
        }
        foreach (var (name, values) in Ini.Parse(credentialsText))
        {
            if (!merged.TryGetValue(name, out var existing)) merged[name] = existing = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in values) existing[k] = v;
        }

        var result = new List<ImportedProfile>();
        foreach (var (name, values) in merged.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            if (!values.TryGetValue("aws_access_key_id", out var accessKey) || !values.TryGetValue("aws_secret_access_key", out var secret)) continue;
            var region = values.GetValueOrDefault("region") ?? "us-east-1";
            var endpointText = values.GetValueOrDefault("s3.endpoint_url") ?? values.GetValueOrDefault("endpoint_url");
            var endpoint = endpointText is { Length: > 0 } ? new Uri(endpointText) : Ini.AwsEndpoint(region);
            var addressing = values.GetValueOrDefault("s3.addressing_style") switch
            {
                "path" => AddressingStyle.PathStyle,
                "virtual" => AddressingStyle.VirtualHosted,
                _ => endpointText is { Length: > 0 } ? AddressingStyle.PathStyle : AddressingStyle.VirtualHosted,
            };
            result.Add(new ImportedProfile(new ConnectionProfile($"aws-{name}", endpoint, accessKey, region, addressing), secret, "AWS CLI"));
        }
        return result;
    }
}

/// <summary>S3-type remotes from rclone.conf (rclone stores S3 keys in plain text).</summary>
public static class RcloneConfigImporter
{
    public static string DefaultPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "rclone", "rclone.conf");

    public static IReadOnlyList<ImportedProfile> ImportFromDefaultLocation() =>
        File.Exists(DefaultPath) ? Parse(File.ReadAllText(DefaultPath)) : [];

    public static IReadOnlyList<ImportedProfile> Parse(string text)
    {
        var result = new List<ImportedProfile>();
        foreach (var (name, values) in Ini.Parse(text))
        {
            if (values.GetValueOrDefault("type") != "s3") continue;
            if (!values.TryGetValue("access_key_id", out var accessKey) || !values.TryGetValue("secret_access_key", out var secret)) continue;
            var region = values.GetValueOrDefault("region") is { Length: > 0 } r ? r : "us-east-1";
            var endpointText = values.GetValueOrDefault("endpoint");
            var hasEndpoint = endpointText is { Length: > 0 };
            var endpoint = hasEndpoint ? new Uri(endpointText!.Contains("://") ? endpointText : "https://" + endpointText) : Ini.AwsEndpoint(region);
            var addressing = !hasEndpoint || values.GetValueOrDefault("force_path_style") == "false"
                ? AddressingStyle.VirtualHosted
                : AddressingStyle.PathStyle;
            result.Add(new ImportedProfile(new ConnectionProfile($"rclone-{name}", endpoint, accessKey, region, addressing), secret, "rclone"));
        }
        return result;
    }
}
