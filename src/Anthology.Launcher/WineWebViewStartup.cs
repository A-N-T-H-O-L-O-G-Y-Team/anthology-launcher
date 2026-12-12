using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Anthology.Launcher;

internal static class WineWebViewStartup
{
    internal static string? BrowserDirectory { get; private set; }
    private const string InstallerHash = "9B5CA0A259E6FC9B57230089258BB2EE1DE74A9ED52F88D06B4AC354A8A68C70";

    internal static async Task<bool> PrepareAsync()
    {
        if (!WineWebViewRuntime.IsWine) return true;
        try
        {
            Log("Starting Windows launcher in Wine/PortProton. " +
                System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(
                    typeof(App).Assembly)?.InformationalVersion);
            BrowserDirectory = FindInstalledRuntime();
            if (BrowserDirectory is null)
            {
                var installer = Path.Combine(AppContext.BaseDirectory, "Prerequisites", "AnthologyLauncher.WebView2Setup.exe");
                if (!File.Exists(installer))
                    throw new FileNotFoundException("Отсутствует комплектный установщик WebView2. Восстановите пакет лаунчера.", installer);
                await using (var stream = File.OpenRead(installer))
                    if (Convert.ToHexString(await SHA256.HashDataAsync(stream)) != InstallerHash)
                        throw new InvalidDataException("Проверка установщика WebView2 не пройдена. Повторно скачайте пакет лаунчера.");
                // One-click Proton entry: no installer questions or second launch workflow.
                // The official signed prerequisite runs silently in the inherited prefix.
                using var process = Process.Start(new ProcessStartInfo(installer, "/silent /install")
                    { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = Path.GetDirectoryName(installer)! })
                    ?? throw new InvalidOperationException("Не удалось открыть установщик WebView2.");
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                await process.WaitForExitAsync(timeout.Token);
                Log("WebView2 installer exit: " + process.ExitCode);
                BrowserDirectory = FindInstalledRuntime()
                    ?? throw new InvalidOperationException($"Автоматическая подготовка WebView2 в окружении Proton не завершилась. Код установщика: {process.ExitCode}.");
            }

            // Winetricks' webview2 verb applies this per-browser workaround for Wine bug 58921.
            // Never change the Windows version of the launcher, game or whole prefix.
            const string keyPath = @"Software\Wine\AppDefaults\msedgewebview2.exe";
            using (var existing = Registry.CurrentUser.OpenSubKey(keyPath))
            {
                if (existing?.GetValue("Version") is null)
                {
                    using var key = Registry.CurrentUser.CreateSubKey(keyPath);
                    key.SetValue("Version", "win7", RegistryValueKind.String);
                }
            }
            Log("Using actual WebView2: " + BrowserDirectory);
            // Pin the real browser path, bypassing Wine's registry-only WebView2 placeholder.
            Environment.SetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", BrowserDirectory);
            _ = await CoreWebView2Environment.CreateAsync(BrowserDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "A.N.T.H.O.L.O.G.Y", "LauncherNext", "WebView2"));
            Log("WebView2 environment created.");
            return true;
        }
        catch (Exception error)
        {
            ReportFailure(error);
            return false;
        }
    }

    internal static void ReportFailure(Exception error)
    {
        Log(error.ToString());
        System.Windows.MessageBox.Show("Не удалось открыть Windows-лаунчер через PortProton.\n\n" + error.Message
            + "\n\nЖурнал / Log:\n" + PortProtonDiagnostics.LogPath, "A.N.T.H.O.L.O.G.Y / PortProton",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    internal static bool IsWebViewFailure(Exception error) =>
        error.ToString().Contains("WebView2", StringComparison.OrdinalIgnoreCase)
        || error.ToString().Contains("WebViewManager", StringComparison.OrdinalIgnoreCase);

    private static string? FindInstalledRuntime()
    {
        var configured = Environment.GetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER");
        if (!string.IsNullOrWhiteSpace(configured) && WineWebViewRuntime.IsRealRuntime(configured)) return configured;
        return WineWebViewRuntime.FindRuntime(new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => Path.Combine(path, "Microsoft", "EdgeWebView", "Application")));
    }

    internal static void Log(string message) => PortProtonDiagnostics.Log(message);
}
