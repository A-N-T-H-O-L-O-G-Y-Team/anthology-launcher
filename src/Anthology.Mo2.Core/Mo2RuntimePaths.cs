namespace Anthology.Mo2.Core;

/// <summary>Translate only at the native Linux / Windows MO2 configuration boundary.</summary>
public static class Mo2RuntimePaths
{
    public static string ToGamePath(string path) => OperatingSystem.IsLinux() && path.StartsWith('/')
        ? ToWindowsZPath(path) : path;

    public static string ToNativePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (!OperatingSystem.IsLinux()) return normalized.Replace('/', Path.DirectorySeparatorChar);
        var prefix = Environment.GetEnvironmentVariable("WINEPREFIX");
        return FromWindowsPath(normalized, prefix);
    }

    public static string ToWindowsZPath(string path)
    {
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\0'))
            throw new ArgumentException("Expected an absolute Linux path.", nameof(path));
        return "Z:" + path.Replace('/', '\\');
    }

    public static string FromWindowsPath(string path, string? prefix)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("Z:/", StringComparison.OrdinalIgnoreCase)) return normalized[2..];
        if (normalized.StartsWith("C:/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(prefix))
            return Path.Combine(prefix, "drive_c", normalized[3..]);
        // Unknown drive mappings must not be silently treated as Linux absolute paths.
        return normalized;
    }
}
