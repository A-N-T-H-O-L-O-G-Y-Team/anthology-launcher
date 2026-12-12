using System.Net;
using System.Security.Cryptography;
using Anthology.Update.Core;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Anthology.Launcher;

internal static class Program
{
    internal static bool RestartRequested { get; set; }
    // GTK must own the original process thread. Do not turn this into async Main.
    [STAThread]
    public static int Main(string[] args)
    {
        try { return Run(args.Contains("--headless", StringComparer.Ordinal)); }
        catch (Exception error)
        {
            Console.Error.WriteLine("Anthology could not start. See Logs/linux-host.log.\n" + error);
            return 1;
        }
    }

    private static int Run(bool headless)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        });
        builder.Logging.ClearProviders(); // The private session URL must not be written to HTTP request logs.
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.WebHost.UseStaticWebAssets(); // Also resolve framework assets when running an un-published build.
        builder.Services.AddRazorComponents().AddInteractiveServerComponents(o =>
        {
            o.DetailedErrors = false;
            o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddSingleton<LinuxViewLease>();
        builder.Services.AddSingleton(new HttpClient(GoogleDriveDownloadClient.CreateHttpMessageHandler()) { Timeout = Timeout.InfiniteTimeSpan });
        LinuxHostServices.Register(builder.Services);
        var app = builder.Build();
        try
        {
            var settings = app.Services.GetRequiredService<LauncherSettingsStore>();
            Directory.CreateDirectory(settings.DataRoot);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(settings.DataRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            FileStream instanceLock;
            try { instanceLock = new FileStream(Path.Combine(settings.DataRoot, "linux-host.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Console.Error.WriteLine("Лаунчер Linux уже запущен. Закройте предыдущий процесс или откройте его окно."); return 1; }
            using var ownedLock = instanceLock;
            LinuxRuntime.Initialize(settings.DataRoot);
            var initialSettings = settings.LoadAsync().GetAwaiter().GetResult();
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var guard = new LinuxSessionGuard(secret);
            app.Use(guard.InvokeAsync);
            app.UseStaticFiles();
            app.UseAntiforgery();
            app.MapStaticAssets();
            app.MapRazorComponents<LinuxRoot>().AddInteractiveServerRenderMode();
            app.StartAsync().GetAwaiter().GetResult();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            guard.Origin = address;
            var url = new Uri(address + "/_session?key=" + secret);
            if (headless)
            {
                // Explicit diagnostics only. Normal startup never opens a browser or prints the secret.
                Console.WriteLine("Headless diagnostic session (private): " + url);
                app.WaitForShutdownAsync().GetAwaiter().GetResult();
            }
            else
            {
                var window = new LinuxWindowFacade(initialSettings, settings.DataRoot,
                    app.Services.GetRequiredService<LauncherOperationGate>());
                try { window.Run(url); }
                finally { LinuxWindowFacade.Detach(window); }
                app.StopAsync().GetAwaiter().GetResult();
            }
            return RestartRequested ? 42 : 0;
        }
        finally { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
