using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Anthology.Mo2.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Anthology.Launcher;

public partial class App : System.Windows.Application
{
    private static readonly string SingleInstanceMutexName = CreateSingleInstanceMutexName();
    private ServiceProvider? _serviceProvider;
    private static Mutex? _singleInstanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (WineWebViewRuntime.IsWine)
        {
            PortProtonDiagnostics.Log("Application startup: " + Environment.ProcessPath);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                PortProtonDiagnostics.Log("Unhandled managed exception; terminating=" + args.IsTerminating + ": " + args.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (_, args) =>
                PortProtonDiagnostics.Log("Unobserved background exception: " + args.Exception);
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            if (WineWebViewRuntime.IsWine) PortProtonDiagnostics.Log("Another instance of this installation owns the mutex; activating its window.");
            ActivateExistingWindow();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        if (WineWebViewRuntime.IsWine)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            System.Windows.Forms.Application.SetUnhandledExceptionMode(
                System.Windows.Forms.UnhandledExceptionMode.CatchException);
            System.Windows.Forms.Application.ThreadException += (_, args) =>
            {
                WineWebViewStartup.ReportFailure(args.Exception);
                Shutdown(1);
            };
            DispatcherUnhandledException += (_, args) =>
            {
                args.Handled = true;
                WineWebViewStartup.ReportFailure(args.Exception);
                Shutdown(1);
            };
            if (!await WineWebViewStartup.PrepareAsync()) { Shutdown(1); return; }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }

        var services = new ServiceCollection();
        if (WineWebViewRuntime.IsWine)
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider, PortProtonLoggerProvider>();
        LauncherWebViewHost.AddServices(services, WineWebViewRuntime.IsWine);
        services.AddSingleton(new HttpClient(Anthology.Update.Core.GoogleDriveDownloadClient.CreateHttpMessageHandler())
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = new Version(2, 0),
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        });
        services.AddSingleton<LauncherSettingsStore>();
        services.AddSingleton<OfflineTranslationService>();
        services.AddSingleton<CommunityClient>();
        services.AddSingleton<RelayChatClient>();
        services.AddSingleton<SaveProvenanceService>();
        services.AddSingleton<LauncherBridge>();
        services.AddSingleton<Mo2IntegrationService>();
        services.AddSingleton<AnomalyConfigurationService>();
        services.AddSingleton<AnomalySaveCatalogService>();
        services.AddSingleton<BugReportDiagnosticBundleService>();
        services.AddScoped(_ => new Anthology.SupportMail.SupportMailbox(developer: false));
        services.AddSingleton<LauncherOperationGate>();
        services.AddSingleton<LauncherReleaseHistoryStore>();
        services.AddSingleton<LauncherUpdateService>();
        services.AddSingleton<BundledInstallerService>();
        services.AddSingleton<SetupLauncherService>();

        _serviceProvider = services.BuildServiceProvider();
        Resources["services"] = _serviceProvider;
        var settingsStore = _serviceProvider.GetRequiredService<LauncherSettingsStore>();
        try
        {
            await settingsStore.LoadAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Windows.MessageBox.Show(exception.Message, "Не удалось открыть настройки лаунчера",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        var window = new MainWindow(
            _serviceProvider.GetRequiredService<LauncherOperationGate>(),
            settingsStore);
        MainWindow = window;
        window.ApplyLauncherMode(settingsStore.Current);
        window.Show();
        if (WineWebViewRuntime.IsWine) PortProtonDiagnostics.Log("Main window shown.");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (WineWebViewRuntime.IsWine) PortProtonDiagnostics.Log("WPF application exit requested: " + e.ApplicationExitCode);
        _serviceProvider?.Dispose();
        if (_singleInstanceMutex is not null)
        {
            _singleInstanceMutex.ReleaseMutex();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    private static void ActivateExistingWindow()
    {
        using var current = Process.GetCurrentProcess();
        var currentExecutablePath = GetCurrentExecutablePath(current);
        foreach (var process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                if (process.Id == current.Id)
                {
                    continue;
                }

                try
                {
                    var windowHandle = process.MainWindowHandle;
                    var candidateExecutablePath = process.MainModule?.FileName;
                    if (windowHandle == IntPtr.Zero
                        || string.IsNullOrWhiteSpace(candidateExecutablePath)
                        || !Path.GetFullPath(candidateExecutablePath).Equals(
                            currentExecutablePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ShowWindowAsync(windowHandle, 9);
                    SetForegroundWindow(windowHandle);
                    break;
                }
                catch (Exception exception) when (exception is ArgumentException
                                                    or InvalidOperationException
                                                    or System.ComponentModel.Win32Exception
                                                    or NotSupportedException
                                                    or System.Security.SecurityException
                                                    or UnauthorizedAccessException)
                {
                    // The process can exit or become inaccessible while it is inspected.
                }
            }
        }
    }

    private static string CreateSingleInstanceMutexName()
    {
        var launcherDirectory = new DirectoryInfo(Path.GetFullPath(AppContext.BaseDirectory));
        var deploymentRoot = launcherDirectory.Parent?.FullName ?? launcherDirectory.FullName;
        var normalizedRoot = Path.GetFullPath(deploymentRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedRoot)));
        return $@"Local\AnthologyLauncherNext_{identity[..24]}";
    }

    private static string GetCurrentExecutablePath(Process current)
    {
        var executablePath = Environment.ProcessPath ?? current.MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("Cannot resolve the launcher executable path.");
        }

        return Path.GetFullPath(executablePath);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
