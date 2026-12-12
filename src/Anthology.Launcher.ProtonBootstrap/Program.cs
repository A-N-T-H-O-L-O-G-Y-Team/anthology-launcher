using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Anthology.Launcher.ProtonBootstrap;

internal static class Program
{
    private const string ExecutableName = "AnthologyLauncher.Proton.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        string? root = null;
        try
        {
            if (args.Length >= 2 && args[0] == "--session")
            {
                root = Path.GetFullPath(args[1]);
                var sessions = Path.Combine(root, "Update", "PortProtonBootstrap");
                var own = Path.GetFullPath(Environment.ProcessPath!);
                if (!own.StartsWith(sessions + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(own) != ExecutableName
                    || !Guid.TryParseExact(new DirectoryInfo(AppContext.BaseDirectory).Name, "N", out _))
                    throw new InvalidDataException("Invalid bootstrap session.");
                PendingUpdate.AssertNoLinks(own, root);
                try { return Run(root, args[2..]); }
                finally { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "complete"), root); }
            }
            root = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.FullName;
            if (!Path.GetFullPath(Environment.ProcessPath!).Equals(Path.Combine(root, "Bootstrap", ExecutableName), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Bootstrap must be installed in AnthologyLauncher/Bootstrap.");
            var sessionRoot = Path.Combine(root, "Update", "PortProtonBootstrap");
            PendingUpdate.AssertNoLinks(sessionRoot, root);
            Directory.CreateDirectory(sessionRoot);
            CleanupCompleted(sessionRoot, root);
            var job = Path.Combine(sessionRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            var worker = Path.Combine(job, ExecutableName);
            File.Copy(Environment.ProcessPath!, worker);
            var start = new ProcessStartInfo(worker) { UseShellExecute = false, WorkingDirectory = root };
            start.ArgumentList.Add("--session"); start.ArgumentList.Add(root);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Could not start update worker.");
            return 0;
        }
        catch (Exception error)
        {
            PortProtonDiagnostics.Log("Bootstrap failure: " + error);
            try
            {
                var logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "A.N.T.H.O.L.O.G.Y", "LauncherNext", "Logs");
                Directory.CreateDirectory(logs);
                File.AppendAllText(Path.Combine(logs, "portproton-bootstrap.log"), DateTimeOffset.UtcNow + "\n" + error + "\n");
            }
            catch (Exception) { }
            _ = MessageBox(IntPtr.Zero, "Ошибка запуска / Launch error:\n\n" + error.Message,
                "A.N.T.H.O.L.O.G.Y / PortProton", 0x10);
            return 1;
        }
    }

    private static int Run(string root, string[] args)
    {
        var launcher = Path.Combine(root, "App", "AnthologyLauncher.Next.exe");
        PortProtonDiagnostics.Log("Bootstrap session: " + launcher);
        if (args.Length != 0)
        {
            if (args.Length != 3 || !int.TryParse(args[0], out var pid) || !long.TryParse(args[1], out var ticks)
                || !Path.GetFullPath(args[2]).Equals(launcher, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid restart arguments.");
            try
            {
                using var previous = Process.GetProcessById(pid);
                if (previous.StartTime.ToUniversalTime().Ticks == ticks
                    && string.Equals(previous.MainModule?.FileName, launcher, StringComparison.OrdinalIgnoreCase)
                    && !previous.WaitForExit(60000)) throw new IOException("Close the previous launcher before applying its update.");
            }
            catch (ArgumentException) { } // Original process already exited.
        }
        PendingUpdate.AssertNoLinks(Path.Combine(root, "Update", "launcher-bootstrap.lock"), root);
        using var gate = new FileStream(Path.Combine(root, "Update", "launcher-bootstrap.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        for (var restart = 0; restart < 4; restart++)
        {
            AssertNoRunningRuntime(root);
            var applied = PendingUpdate.Apply(root);
            PortProtonDiagnostics.Log("Pending patch applied: " + applied);
            using var current = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(launcher) { WorkingDirectory = Path.GetDirectoryName(launcher)!, UseShellExecute = false };
            start.Environment["ANTHOLOGY_LAUNCHER_BOOTSTRAPPED"] = "1";
            start.Environment["ANTHOLOGY_LAUNCHER_BOOTSTRAP_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["ANTHOLOGY_LAUNCHER_BOOTSTRAP_STARTED_AT_UTC_TICKS"] = current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["ANTHOLOGY_LAUNCHER_BOOTSTRAP_PROCESS_PATH"] = Environment.ProcessPath!;
            start.Environment["ANTHOLOGY_LAUNCHER_BOOTSTRAP_LOCK_PATH"] = Path.Combine(root, "Update", "launcher-bootstrap.lock");
            start.Environment["ANTHOLOGY_LAUNCHER_ROOT"] = root;
            start.Environment["ANTHOLOGY_DATA_ROOT"] = LauncherLocalDataRoot.TryResolveOverride(root) ?? Path.Combine(root, "Data");
            var game = Directory.GetParent(root)!.FullName;
            start.Environment["ANTHOLOGY_GAME_ROOT"] = game;
            var project = Directory.GetParent(game)!.FullName;
            start.Environment["ANTHOLOGY_MO2_ROOT"] = new[] { "Modpack 1.5.3 — Anthology", "Modpack-1.5.3- Anthology 2.1", "SYS_A.N.T.H.O.L.O.G.Y_mo2_CBT" }
                .Select(name => Path.Combine(project, name)).FirstOrDefault(path => File.Exists(Path.Combine(path, "ModOrganizer.exe"))) ?? "";
            using var api = StartLocalApiIfNeeded(root);
            try
            {
                using var app = Process.Start(start) ?? throw new IOException("Could not start Windows launcher.");
                PortProtonDiagnostics.Log("Started launcher PID " + app.Id + "; version " + FileVersionInfo.GetVersionInfo(Path.Combine(root, "App", "AnthologyLauncher.Next.dll")).ProductVersion);
                app.WaitForExit();
                // The supervising process survives native/JIT crashes of the UI:
                // record their exit code in the SAME log the player already sends.
                PortProtonDiagnostics.Log(PortProtonDiagnostics.DescribeExit(app.ExitCode));
                if (!File.Exists(PendingUpdate.Descriptor(root))) return app.ExitCode;
            }
            finally
            {
                // Only this exact process was created by this worker. Never stop another server.
                if (api is not null && !api.HasExited) { api.Kill(); api.WaitForExit(10000); }
            }
        }
        throw new IOException("Too many automatic restarts. Restart AnomalyLauncher.exe manually.");
    }

    private static Process? StartLocalApiIfNeeded(string root)
    {
        var executable = Path.Combine(root, "Services", "CommunityApi", "Anthology.Community.Api.exe");
        if (!File.Exists(executable)) return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            using var health = JsonDocument.Parse(http.GetStringAsync("http://127.0.0.1:5249/health").GetAwaiter().GetResult());
            if (health.RootElement.TryGetProperty("service", out var service) && service.GetString() == "anthology-community-server") return null;
            throw new IOException("Port 5249 is occupied by another service.");
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
        return Process.Start(new ProcessStartInfo(executable, "--urls http://127.0.0.1:5249")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)! });
    }

    private static void AssertNoRunningRuntime(string root)
    {
        foreach (var name in new[] { "AnthologyLauncher.Next", "Anthology.Community.Api" })
        foreach (var process in Process.GetProcessesByName(name))
        using (process)
        {
            if (process.HasExited) continue;
            var path = process.MainModule?.FileName;
            if (path is not null && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Close the already running launcher/server for this installation.");
        }
    }

    private static void CleanupCompleted(string sessions, string root)
    {
        foreach (var directory in Directory.EnumerateDirectories(sessions))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
            PendingUpdate.AssertNoLinks(directory, root);
            var marker = Path.Combine(directory, "complete");
            if (!File.Exists(marker)) continue;
            PendingUpdate.AssertNoLinks(marker, root);
            if (new FileInfo(marker).Length > 32768 || File.ReadAllText(marker) != root) continue;
            if (Directory.EnumerateDirectories(directory).Any()
                || Directory.EnumerateFiles(directory).Any(p => Path.GetFileName(p) is not (ExecutableName or "complete"))) continue;
            var worker = Path.Combine(directory, ExecutableName);
            PendingUpdate.AssertNoLinks(worker, root);
            try { File.Delete(worker); File.Delete(marker); Directory.Delete(directory); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint type);
}
