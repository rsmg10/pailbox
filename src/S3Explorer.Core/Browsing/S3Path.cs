namespace S3Explorer.Core.Browsing;

/// <summary>S3 has no folders, only keys; a "folder" is a key prefix ending in '/'.</summary>
public static class S3Path
{
    public static bool IsFolder(string key) => key.EndsWith('/');

    public static string Parent(string key)
    {
        var trimmed = key.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? "" : trimmed[..(slash + 1)];
    }

    public static string Name(string key)
    {
        var trimmed = key.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    public static string Folder(string parent, string name) => NormalizeFolder(parent) + name.Trim('/') + "/";

    public static string NormalizeFolder(string prefix) => prefix.Length == 0 || prefix.EndsWith('/') ? prefix : prefix + "/";

    public static string Relative(string prefix, string key) =>
        key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : throw new ArgumentException($"'{key}' is not under '{prefix}'");

    public static IReadOnlyList<(string Name, string Prefix)> Breadcrumbs(string prefix)
    {
        var crumbs = new List<(string, string)>();
        var current = "";
        foreach (var part in prefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += part + "/";
            crumbs.Add((part, current));
        }
        return crumbs;
    }

    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Name can't be empty.", nameof(name));
        if (name.Contains('/')) throw new ArgumentException("Name can't contain '/'.", nameof(name));
        if (name is "." or "..") throw new ArgumentException("Name can't be '.' or '..'.", nameof(name));
    }

    /// <summary>"report.pdf" → "report (1).pdf", the first variant <paramref name="isTaken"/> rejects.</summary>
    public static string UniqueName(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        var extension = Path.GetExtension(name);
        var stem = name[..^extension.Length];
        for (var i = 1; ; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            if (!isTaken(candidate)) return candidate;
        }
    }
}
