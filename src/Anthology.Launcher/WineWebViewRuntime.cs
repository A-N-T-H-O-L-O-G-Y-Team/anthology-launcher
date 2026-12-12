using System.IO;
using System.Runtime.InteropServices;

namespace Anthology.Launcher;

/// <summary>Wine's registry advertises a WebView2 stub. Require a real browser on disk.</summary>
internal static class WineWebViewRuntime
{
    internal static bool IsWine { get; } = DetectWine();

    private static bool DetectWine()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var module = GetModuleHandle("ntdll.dll");
        return module != IntPtr.Zero && GetProcAddress(module, "wine_get_version") != IntPtr.Zero;
    }

    internal static string? FindRuntime(IEnumerable<string> applicationRoots)
    {
        return applicationRoots.Where(Directory.Exists).SelectMany(root =>
        {
            try { return Directory.GetDirectories(root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }).Select(path => (Path: path, Version: Version.TryParse(Path.GetFileName(path), out var v) ? v : null))
            .Where(item => item.Version is not null && IsRealRuntime(item.Path))
            .OrderByDescending(item => item.Version).Select(item => item.Path).FirstOrDefault();
    }

    internal static bool IsRealRuntime(string directory)
    {
        try
        {
            // The fake Wine runtime has only a small DLL and no browser EXE.
            return new FileInfo(Path.Combine(directory, "msedgewebview2.exe")) is { Exists: true, Length: > 1_000_000 }
                && new FileInfo(Path.Combine(directory, "EBWebView", "x64", "EmbeddedBrowserWebView.dll")) is { Exists: true, Length: > 100_000 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
