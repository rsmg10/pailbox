namespace S3Explorer.Desktop.Services;

public static class Formatting
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Bytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {Units[unit]}";
    }

    public static string Date(DateTime? value) => value is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";

    public static IReadOnlyList<string> SplitList(string? text) =>
        (text ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
