using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Anthology.Launcher;

internal static partial class UserDownloadsFolder
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    internal static string Resolve()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home))
            throw new IOException("Не удалось определить домашнюю папку для загрузки файла.");

        return (OperatingSystem.IsWindows() ? WindowsDownloads()
            : OperatingSystem.IsLinux() ? LinuxDownloads(home) : null)
            ?? Path.Combine(home, "Downloads");
    }

    private static string? WindowsDownloads()
    {
        const int alreadyInitializedWithDifferentMode = unchecked((int)0x80010106);
        var result = CoInitializeEx(IntPtr.Zero, 2);
        if (result < 0 && result != alreadyInitializedWithDifferentMode) return null;
        var path = IntPtr.Zero;
        try
        {
            const uint doNotVerify = 0x4000;
            if (SHGetKnownFolderPath(DownloadsId, doNotVerify, IntPtr.Zero, out path) < 0) return null;
            var folder = Marshal.PtrToStringUni(path);
            return !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder) ? folder : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
            if (result >= 0) CoUninitialize();
        }
    }

    private static string? LinuxDownloads(string home)
    {
        var configuration = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(configuration) || !Path.IsPathFullyQualified(configuration))
            configuration = Path.Combine(home, ".config");
        try
        {
            var configPath = Path.Combine(configuration, "user-dirs.dirs");
            return File.Exists(configPath) ? ReadLinuxDownloads(File.ReadLines(configPath), home) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? ReadLinuxDownloads(IEnumerable<string> settings, string home)
    {
        const string prefix = "XDG_DOWNLOAD_DIR=";
        foreach (var line in settings)
        {
            var entry = line.Trim();
            if (!entry.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var value = entry[prefix.Length..].Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"') continue;
            var folder = value[1..^1];
            if (folder == "$HOME") return home;
            if (folder.StartsWith("$HOME/", StringComparison.Ordinal))
                folder = home.TrimEnd('/') + folder[5..];
            folder = EscapedCharacter().Replace(folder, "$1");
            if (folder.StartsWith('/') && !folder.Contains('\0')) return folder;
        }
        return null;
    }

    [GeneratedRegex(@"\\([\\$""])", RegexOptions.CultureInvariant)]
    private static partial Regex EscapedCharacter();

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint mode);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}
