using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Anthology.Mo2.Core;

namespace Anthology.Launcher;

public sealed record LinuxRuntimeConfiguration(string Proton = "", string CompatData = "", string SteamRoot = "",
    string RuntimeKind = "steam-proton", string PortProtonRoot = "", string PortProtonPrefix = "DEFAULT",
    string PortProtonWine = "", string PortProtonVulkan = "6");

internal static class LinuxRuntime
{
    private static LinuxRuntimeConfiguration _configuration = new();
    public static LinuxRuntimeConfiguration Configuration => _configuration;
    public static string DataRoot { get; private set; } = "";
    public static bool IsConfigured => Configuration.RuntimeKind == "portproton"
        ? !string.IsNullOrWhiteSpace(Configuration.PortProtonRoot) && !string.IsNullOrWhiteSpace(Configuration.PortProtonWine)
        : !string.IsNullOrWhiteSpace(Configuration.Proton);
    internal static string PrefixPath(LinuxRuntimeConfiguration c) => c.RuntimeKind == "portproton"
        ? PortProtonRuntime.PrefixPath(c) : Path.Combine(c.CompatData, "pfx");

    public static void Initialize(string dataRoot)
    {
        DataRoot = dataRoot;
        PortProtonRuntime.CleanupCompleted(dataRoot);
        var path = Path.Combine(dataRoot, "linux-runtime.json");
        if (File.Exists(path)) _configuration = JsonSerializer.Deserialize<LinuxRuntimeConfiguration>(File.ReadAllText(path)) ?? new();
        else _configuration = new(Environment.GetEnvironmentVariable("ANTHOLOGY_PROTON") ?? "",
            Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH") ?? "",
            Environment.GetEnvironmentVariable("STEAM_COMPAT_CLIENT_INSTALL_PATH") ?? DetectSteam());
        if (IsConfigured) Environment.SetEnvironmentVariable("WINEPREFIX", PrefixPath(_configuration));
    }

    public static void Save(LinuxRuntimeConfiguration configuration)
    {
        Validate(configuration);
        var temporary = Path.Combine(DataRoot, "linux-runtime.json.new");
        File.WriteAllText(temporary, JsonSerializer.Serialize(configuration));
        File.Move(temporary, Path.Combine(DataRoot, "linux-runtime.json"), true);
        _configuration = configuration;
        Environment.SetEnvironmentVariable("WINEPREFIX", PrefixPath(configuration));
    }

    public static void ValidateCurrent() => Validate(Configuration);

    public static void Validate(LinuxRuntimeConfiguration configuration)
    {
        if (configuration.RuntimeKind == "portproton")
        {
            PortProtonRuntime.Validate(configuration);
            ValidateZDrive(PrefixPath(configuration));
            return;
        }
        if (configuration.RuntimeKind != "steam-proton") throw new InvalidOperationException("Выберите Steam Proton или PortProton.");
        if (!Path.IsPathFullyQualified(configuration.Proton) || !File.Exists(configuration.Proton)
            || Path.GetFileName(configuration.Proton) != "proton")
            throw new InvalidOperationException("Выберите файл proton внутри установленного Proton. Сам лаунчер запускается нативно, не через Proton.");
        if (!Path.IsPathFullyQualified(configuration.CompatData)
            || !Directory.Exists(Path.Combine(configuration.CompatData, "pfx", "drive_c")))
            throw new InvalidOperationException("Выберите существующую папку compatdata игры, внутри которой находится pfx/drive_c. Новый префикс автоматически не создаётся.");
        if (!Path.IsPathFullyQualified(configuration.SteamRoot) || !Directory.Exists(configuration.SteamRoot))
            throw new InvalidOperationException("Укажите папку установленного Steam.");
        ValidateZDrive(PrefixPath(configuration));
    }

    private static void ValidateZDrive(string prefix)
    {
        if (OperatingSystem.IsLinux())
        {
            var z = new DirectoryInfo(Path.Combine(prefix, "dosdevices", "z:"));
            if (z.ResolveLinkTarget(true)?.FullName != "/")
                throw new InvalidOperationException("В выбранном префиксе Proton диск Z: должен указывать на /. Настройки префикса автоматически не меняются.");
        }
    }

    public static Process? Start(ProcessStartInfo original)
    {
        if (original.FileName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            var path = original.ArgumentList.Last();
            var info = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            info.ArgumentList.Add(File.Exists(path) ? Path.GetDirectoryName(path)! : path);
            return Process.Start(info);
        }
        ValidateCurrent();
        if (Configuration.RuntimeKind == "portproton") return PortProtonRuntime.Start(original, Configuration, DataRoot);
        var start = CreateStartInfo(original, Configuration);
        // Keep launch diagnostics even if Proton fails before a window appears.
        var logs = Path.Combine(DataRoot, "Logs"); Directory.CreateDirectory(logs);
        // Inherit stdout/stderr from Start-Anthology.sh (bounded linux-host.log).
        // MO2 callers dispose their Process handle after the startup probe; owning
        // redirected pipes here would close them and could SIGPIPE a running Proton.
        var log = new BoundedRuntimeLog(Path.Combine(logs, "last-proton-launch.log"));
        log.Append($"{DateTimeOffset.Now:O} | Proton: {Configuration.Proton} | Program: {original.FileName}");
        Process process;
        try { process = Process.Start(start) ?? throw new IOException("Proton не запустился."); }
        catch (System.ComponentModel.Win32Exception e)
        {
            log.Append(e.Message);
            throw new InvalidOperationException("Proton не удалось запустить. Проверьте права на исполнение файла proton. Подробности: " + logs, e);
        }
        log.Append($"Started process {process.Id}; Proton output: {Path.Combine(logs, "linux-host.log")}");
        return process;
    }

    public static ProcessStartInfo CreateStartInfo(ProcessStartInfo original, LinuxRuntimeConfiguration configuration)
    {
        var start = new ProcessStartInfo(configuration.Proton) { UseShellExecute = false, WorkingDirectory = original.WorkingDirectory };
        start.ArgumentList.Add("run");
        var extension = Path.GetExtension(original.FileName).ToLowerInvariant();
        if (extension is ".bat" or ".cmd")
        {
            // A batch filename is data, never a shell expression. Reject cmd metacharacters.
            if (original.FileName.IndexOfAny(['"', '%', '!', '&', '|', '<', '>', '^', '\r', '\n']) >= 0)
                throw new InvalidOperationException("Путь BAT содержит символы, небезопасные для cmd.exe. Выберите прямой EXE-запуск.");
            start.ArgumentList.Add("cmd.exe"); start.ArgumentList.Add("/d"); start.ArgumentList.Add("/s"); start.ArgumentList.Add("/c");
            start.ArgumentList.Add("\"" + Mo2RuntimePaths.ToWindowsZPath(original.FileName) + "\"");
        }
        else start.ArgumentList.Add(original.FileName);
        foreach (var argument in original.ArgumentList.Count > 0 ? original.ArgumentList : SplitWindowsArguments(original.Arguments))
            start.ArgumentList.Add(argument.StartsWith('/') && File.Exists(argument) ? Mo2RuntimePaths.ToWindowsZPath(argument) : argument);
        start.Environment["STEAM_COMPAT_DATA_PATH"] = configuration.CompatData;
        start.Environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = configuration.SteamRoot;
        start.Environment["WINEPREFIX"] = Path.Combine(configuration.CompatData, "pfx");
        return start;
    }

    internal static IReadOnlyList<string> SplitWindowsArguments(string commandLine)
    {
        var arguments = new List<string>();
        var value = new StringBuilder(); var quoted = false; var started = false;
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (char.IsWhiteSpace(c) && !quoted)
            { if (started) { arguments.Add(value.ToString()); value.Clear(); started = false; } continue; }
            started = true;
            if (c == '\\')
            {
                var count = 1;
                while (i + 1 < commandLine.Length && commandLine[i + 1] == '\\') { count++; i++; }
                if (i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    value.Append('\\', count / 2); i++;
                    if (count % 2 == 1) value.Append('"'); else quoted = !quoted;
                }
                else value.Append('\\', count);
            }
            else if (c == '"') quoted = !quoted;
            else value.Append(c);
        }
        if (quoted) throw new InvalidOperationException("В аргументах запуска не закрыты кавычки.");
        if (started) arguments.Add(value.ToString());
        return arguments;
    }

    private static string DetectSteam()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(user, ".local/share/Steam"), Path.Combine(user, ".steam/steam"),
            Path.Combine(user, ".var/app/com.valvesoftware.Steam/data/Steam") }.FirstOrDefault(Directory.Exists) ?? "";
    }

    private sealed class BoundedRuntimeLog(string path)
    {
        private readonly object _gate = new(); private int _bytes;
        public void Append(string? line)
        {
            if (line is null) return;
            lock (_gate)
            {
                if (_bytes > 512 * 1024) return;
                if (line.Length > 4096) line = line[..4096];
                try { if (_bytes == 0) File.WriteAllText(path, ""); File.AppendAllText(path, line + "\n"); _bytes += Encoding.UTF8.GetByteCount(line) + 1; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
