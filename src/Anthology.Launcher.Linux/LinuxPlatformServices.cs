using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Anthology.Contracts;
using Anthology.Update.Core;

namespace Anthology.Launcher;

internal static class LinuxUpdatePolicy
{
    // Keep the signed manifest intact. Filter only the execution plan, both after check and before apply.
    public static UpdateCheckResult GamePackagesOnly(UpdateCheckResult check) => new(
        check.SignedManifest,
        check.Packages.Where(p => p.Package.Kind != PackageKind.Launcher && p.Package.Id != LauncherUpdateService.LauncherPackageId
            || IsUnifiedLauncher(p.Package)).ToArray(), check.TrustedKeyId);

    internal static bool IsUnifiedLauncher(PackageManifest p) => p.Kind == PackageKind.Launcher
        && p.Id == LauncherUpdateService.LauncherPackageId && p.InstallRoot == "game" && p.ArchiveFormat == "zip"
        && p.GetFilePaths().Contains("AnomalyLauncher.sh", StringComparer.Ordinal)
        && p.GetFilePaths().Contains("AnthologyLauncher/App/Linux/App/AnthologyLauncher.Linux", StringComparer.Ordinal)
        && p.GetFilePaths().Contains("AnthologyLauncher/App/Linux/App/Photino.Native.so", StringComparer.Ordinal);
}

public static class SystemDiagnosticsService
{
    public static SystemDiagnosticsSnapshot Collect(string? configuredGameRoot)
    {
        var root = Path.GetFullPath(configuredGameRoot ?? AppContext.BaseDirectory);
        var disk = DriveInfo.GetDrives().Where(d => d.IsReady && (root == d.Name || root.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal)))
            .OrderByDescending(d => d.Name.Length).FirstOrDefault();
        var cpu = ReadLines("/proc/cpuinfo").FirstOrDefault(s => s.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2).Last().Trim() ?? RuntimeInformation.ProcessArchitecture.ToString();
        var memory = ReadLines("/proc/meminfo");
        ulong Bytes(string name) => ulong.TryParse(memory.FirstOrDefault(s => s.StartsWith(name + ":", StringComparison.Ordinal))?
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1), out var kb) ? kb * 1024 : 0;
        return new(cpu, ["Linux: данные GPU не определены"], Bytes("MemTotal"), RuntimeInformation.OSDescription,
            root, disk?.Name ?? "/", "Linux", disk?.DriveFormat ?? "—", disk?.TotalSize ?? 0,
            disk?.AvailableFreeSpace ?? 0, (long)Bytes("SwapTotal"), DateTimeOffset.Now);
    }

    private static string[] ReadLines(string path) => File.Exists(path) ? File.ReadAllLines(path) : [];
}

public static class LauncherDialogService
{
    public static string? SelectFolder(string description, string? initialPath, bool allowCreate = false) => Select(description, initialPath, true, false, "").FirstOrDefault();
    public static string? SelectFile(string title, string filter, string? initialPath) => Select(title, initialPath, false, false, filter).FirstOrDefault();
    public static IReadOnlyList<string> SelectFiles(string title, string filter, string? initialPath) => Select(title, initialPath, false, true, filter);

    private static string[] Select(string title, string? initial, bool folder, bool multiple, string filter)
    {
        if (LinuxWindowFacade.Current is { } window)
            return window.SelectPaths(title, initial, folder, multiple, filter);
        // Diagnostic headless mode has no parent native window.
        var zenity = FindOnPath("zenity");
        var kdialog = FindOnPath("kdialog");
        if (zenity is null && kdialog is null)
            throw new InvalidOperationException("Для выбора файлов нужен zenity или kdialog. Пути игры и MO2 также можно ввести в панели Linux / Proton.");
        var info = new ProcessStartInfo(zenity ?? kdialog!) { UseShellExecute = false, RedirectStandardOutput = true };
        if (zenity is not null)
        {
            info.ArgumentList.Add("--file-selection");
            info.ArgumentList.Add("--title=" + title);
            if (folder) info.ArgumentList.Add("--directory");
            if (multiple) { info.ArgumentList.Add("--multiple"); info.ArgumentList.Add("--separator=\n"); }
            if (!string.IsNullOrWhiteSpace(initial)) info.ArgumentList.Add("--filename=" + initial.TrimEnd('/') + (Directory.Exists(initial) ? "/" : ""));
        }
        else
        {
            info.ArgumentList.Add(folder ? "--getexistingdirectory" : "--getopenfilename");
            info.ArgumentList.Add(initial ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            info.ArgumentList.Add("--title"); info.ArgumentList.Add(title);
            if (multiple) { info.ArgumentList.Add("--multiple"); info.ArgumentList.Add("--separate-output"); }
        }
        using var process = Process.Start(info) ?? throw new IOException("Не удалось открыть диалог выбора файла.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\r')).ToArray() : [];
    }

    internal static string? FindOnPath(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator).Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);
}

internal static class LinuxSavePreview
{
    // Uncompressed top-down BMP is supported by browsers and avoids WPF or native image-library dependencies.
    public static string Encode(int width, int height, byte[] bgra)
    {
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || bgra.Length != checked(width * height * 4))
            throw new InvalidDataException("Некорректный размер превью сохранения.");
        var bytes = new byte[checked(54 + bgra.Length)];
        var span = bytes.AsSpan();
        span[0] = (byte)'B'; span[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(span[2..], bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[10..], 54);
        BinaryPrimitives.WriteInt32LittleEndian(span[14..], 40);
        BinaryPrimitives.WriteInt32LittleEndian(span[18..], width);
        BinaryPrimitives.WriteInt32LittleEndian(span[22..], -height);
        BinaryPrimitives.WriteInt16LittleEndian(span[26..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[28..], 32);
        bgra.CopyTo(span[54..]);
        return "data:image/bmp;base64," + Convert.ToBase64String(bytes);
    }
}
