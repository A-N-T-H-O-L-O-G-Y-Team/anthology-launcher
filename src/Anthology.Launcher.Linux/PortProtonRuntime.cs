using System.Diagnostics;
using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Launcher;

internal static class PortProtonRuntime
{
    internal const string BridgeName = "Anthology.PortProtonBridge.exe";
    private static int _active;
    public static bool IsActive => Volatile.Read(ref _active) > 0;
    public static string LastFailure { get; private set; } = "";

    internal static string PrefixPath(LinuxRuntimeConfiguration c) => Path.Combine(c.PortProtonRoot, "data", "prefixes", c.PortProtonPrefix);

    public static string DetectRoot()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(user, "PortProton"), Path.Combine(user, ".local", "share", "PortWINE", "PortProton") }
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "data", "scripts", "start.sh"))) ?? "";
    }

    // Values are directory basenames, not executable shell configuration supplied by a user.
    internal static bool SafeName(string value) => value.Length is > 0 and <= 100 && value is not "." and not ".."
        && value.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or '.');

    public static string[] Choices(string root, string directory)
    {
        if (directory is not "prefixes" and not "dist") return [];
        try
        {
            var parent = Path.Combine(root, "data", directory);
            if (!Path.IsPathFullyQualified(root) || !Directory.Exists(parent)) return [];
            return Directory.EnumerateDirectories(parent).Where(p => directory == "prefixes"
                    ? Directory.Exists(Path.Combine(p, "drive_c")) : HasWine(p))
                .Select(Path.GetFileName).OfType<string>().Where(SafeName).Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static bool HasWine(string folder) => File.Exists(Path.Combine(folder, "bin", "wine"))
        || !Directory.Exists(Path.Combine(folder, "dist")) && File.Exists(Path.Combine(folder, "files", "bin", "wine"));

    public static void Validate(LinuxRuntimeConfiguration c)
    {
        if (!Path.IsPathFullyQualified(c.PortProtonRoot) || !File.Exists(Path.Combine(c.PortProtonRoot, "data", "scripts", "start.sh")))
            throw new InvalidOperationException("Укажите существующую папку PortProton с data/scripts/start.sh. Для Flatpak требуется отдельная интеграция.");
        if (!SafeName(c.PortProtonPrefix) || !Directory.Exists(Path.Combine(PrefixPath(c), "drive_c")))
            throw new InvalidOperationException("Выберите существующий префикс PortProton (например DEFAULT). Новый префикс не создаётся.");
        if (!SafeName(c.PortProtonWine) || !HasWine(Path.Combine(c.PortProtonRoot, "data", "dist", c.PortProtonWine)))
            throw new InvalidOperationException("Выберите уже установленную версию Wine в PortProton, с которой работает игра.");
        if (c.PortProtonVulkan is not "0" and not "1" and not "2" and not "6")
            throw new InvalidOperationException("Неизвестный режим графики PortProton.");
    }

    internal static byte[] EncodeRequest(IReadOnlyList<string> fields)
    {
        if (fields.Count is < 2 or > 258 || string.IsNullOrWhiteSpace(fields[0]) || string.IsNullOrWhiteSpace(fields[1]))
            throw new InvalidOperationException("Неполная команда запуска PortProton.");
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory, new UTF8Encoding(false, true), true);
        writer.Write("ANTLP001"u8); writer.Write(fields.Count);
        foreach (var field in fields)
        {
            if (field.Contains('\0') || field.Length > 32767) throw new InvalidOperationException("Некорректные аргументы запуска.");
            var bytes = new UTF8Encoding(false, true).GetBytes(field);
            writer.Write(bytes.Length); writer.Write(bytes);
        }
        if (memory.Length > 1024 * 1024) throw new InvalidOperationException("Слишком большая команда запуска.");
        return memory.ToArray();
    }

    internal static string[] RequestFields(ProcessStartInfo original)
    {
        if (!original.FileName.StartsWith('/') || !original.WorkingDirectory.StartsWith('/'))
            throw new InvalidOperationException("Для PortProton укажите абсолютные Linux-пути игры и MO2.");
        if (!Path.GetExtension(original.FileName).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("В режиме PortProton выберите прямой EXE-запуск. BAT/CMD/MSI в этой Linux-сборке не поддерживаются.");
        var args = original.ArgumentList.Count > 0 ? original.ArgumentList.ToArray() : LinuxRuntime.SplitWindowsArguments(original.Arguments);
        return [Mo2RuntimePaths.ToWindowsZPath(original.FileName), Mo2RuntimePaths.ToWindowsZPath(original.WorkingDirectory),
            ..args.Select(a => a.StartsWith('/') && (File.Exists(a) || Directory.Exists(a)) ? Mo2RuntimePaths.ToWindowsZPath(a) : a)];
    }

    internal static string Database(LinuxRuntimeConfiguration c)
    {
        if (!SafeName(c.PortProtonPrefix) || !SafeName(c.PortProtonWine) || c.PortProtonVulkan is not "0" and not "1" and not "2" and not "6")
            throw new InvalidOperationException("Некорректные параметры PortProton.");
        // This DB belongs only to our helper, never to the player's game/MO2 EXE.
        return $"export PW_PREFIX_NAME=\"{c.PortProtonPrefix}\"\nexport PW_WINE_USE=\"{c.PortProtonWine}\"\nexport PW_VULKAN_USE=\"{c.PortProtonVulkan}\"\nexport PORTPROTON_NAME=\"Anthology runtime\"\n";
    }

    internal static ProcessStartInfo CreateStartInfo(string bridge, LinuxRuntimeConfiguration c)
    {
        var start = new ProcessStartInfo("/bin/bash") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(bridge)! };
        foreach (var arg in new[] { Path.Combine(c.PortProtonRoot, "data", "scripts", "start.sh"), "cli", "--launch", bridge }) start.ArgumentList.Add(arg);
        // Inherited Steam state makes PortProton take its steamplay branch instead of CLI.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("STEAM_", StringComparison.Ordinal)
            || k.StartsWith("PROTON_", StringComparison.Ordinal) || k.StartsWith("PW_", StringComparison.Ordinal)
            || k is "WINEPREFIX" or "WINELOADER" or "WINESERVER" or "LAUNCH_PARAMETERS").ToArray()) start.Environment.Remove(key);
        start.Environment["SKIP_CHECK_UPDATES"] = "1";
        return start;
    }

    public static Process Start(ProcessStartInfo original, LinuxRuntimeConfiguration c, string dataRoot)
    {
        var payload = EncodeRequest(RequestFields(original));
        var source = Path.Combine(AppContext.BaseDirectory, "Bridge", BridgeName);
        if (!File.Exists(source)) throw new InvalidOperationException("Linux-пакет неполный: отсутствует Bridge/" + BridgeName);
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            throw new InvalidOperationException("PortProton уже запускает игру или MO2. Дождитесь завершения текущего запуска.");
        var job = Path.Combine(dataRoot, "PortProtonJobs", Guid.NewGuid().ToString("N"));
        Process? process = null;
        try
        {
            LastFailure = "";
            Directory.CreateDirectory(job);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(job, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var bridge = Path.Combine(job, BridgeName);
            File.Copy(source, bridge);
            File.WriteAllBytes(Path.Combine(job, "request.bin"), payload);
            File.WriteAllText(bridge + ".ppdb", Database(c), new UTF8Encoding(false));
            process = Process.Start(CreateStartInfo(bridge, c)) ?? throw new IOException("PortProton не запустился.");
            // Separate handle: MO2 startup probe disposes the handle returned to its caller.
            try { _ = ObserveAsync(Process.GetProcessById(process.Id), job, dataRoot); }
            catch (ArgumentException) when (process.HasExited)
            {
                RecordOutcome(process.ExitCode, job, dataRoot);
                Interlocked.Exchange(ref _active, 0);
            }
            return process;
        }
        catch { Interlocked.Exchange(ref _active, 0); if (process is null) Cleanup(job); throw; }
    }

    private static async Task ObserveAsync(Process process, string job, string dataRoot)
    {
        try
        {
            using (process)
            {
                await process.WaitForExitAsync();
                RecordOutcome(process.ExitCode, job, dataRoot);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        { LastFailure = "Не удалось прочитать результат PortProton: " + e.Message; }
        finally { Interlocked.Exchange(ref _active, 0); }
    }

    private static void RecordOutcome(int exitCode, string job, string dataRoot)
    {
        var status = ReadStatus(job);
        if (exitCode != 0 || status == "bridge-not-started" || status.StartsWith("error ", StringComparison.Ordinal)
            || status.StartsWith("exit ", StringComparison.Ordinal) && status != "exit 0")
            LastFailure = $"Запуск PortProton завершился с ошибкой: {status}; код {exitCode}. Подробности: Logs/linux-host.log и Logs/last-portproton-launch.log.";
        var logs = Path.Combine(dataRoot, "Logs"); Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "last-portproton-launch.log"), $"{DateTimeOffset.Now:O}\nPortProton exit: {exitCode}\nBridge: {status}\n{LastFailure}\n");
        if (Finished(status) || status == "bridge-not-started") Cleanup(job);
    }

    private static bool Finished(string status) => status.StartsWith("exit ", StringComparison.Ordinal) || status.StartsWith("error ", StringComparison.Ordinal);
    private static string ReadStatus(string job)
    {
        var file = new FileInfo(Path.Combine(job, "status.txt"));
        return file.Exists && file.Length <= 128 ? File.ReadAllText(file.FullName).Trim() : "bridge-not-started";
    }

    public static void CleanupCompleted(string dataRoot)
    {
        // The launcher may have closed before its child. Only a bridge-written terminal
        // status permits startup cleanup; never clean an outstanding/unknown launch.
        var parent = Path.Combine(dataRoot, "PortProtonJobs");
        try
        {
            if (!Directory.Exists(parent) || (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var job in Directory.EnumerateDirectories(parent))
                if (Guid.TryParseExact(Path.GetFileName(job), "N", out _) && (File.GetAttributes(job) & FileAttributes.ReparsePoint) == 0 && Finished(ReadStatus(job))) Cleanup(job);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Cleanup(string job)
    {
        // Exact files of this newly created GUID job only; no game or prefix deletion.
        try
        {
            foreach (var file in new[] { BridgeName, BridgeName + ".ppdb", "request.bin", "status.txt", "status.new" }) File.Delete(Path.Combine(job, file));
            if (Directory.Exists(job) && !Directory.EnumerateFileSystemEntries(job).Any()) Directory.Delete(job);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
