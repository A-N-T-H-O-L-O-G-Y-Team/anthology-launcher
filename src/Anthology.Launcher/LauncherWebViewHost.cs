extern alias WinFormsBlazor;

using System.IO;
using System.Windows;
using System.Windows.Forms.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using WpfBlazor = Microsoft.AspNetCore.Components.WebView.Wpf;
using FormsBlazor = WinFormsBlazor::Microsoft.AspNetCore.Components.WebView.WindowsForms;
using FormsServices = WinFormsBlazor::Microsoft.Extensions.DependencyInjection.BlazorWebViewServiceCollectionExtensions;

namespace Anthology.Launcher;

/// <summary>
/// Wine cannot activate Windows.System.DispatcherQueue used by the .NET 10 WPF
/// composition view. Use the official HWND-based Blazor host there, retaining the
/// same Razor application, resources and navigation policy. Never construct the
/// composition control before selecting the backend.
/// </summary>
internal sealed class LauncherWebViewHost : IAsyncDisposable
{
    private readonly WpfBlazor.BlazorWebView? _wpf;
    private readonly WindowsFormsHost? _formsHost;
    internal FrameworkElement Element { get; }
    private Action<double>? _setZoom;
    private double _zoom = 1;

    internal void SetMinimized(bool minimized) =>
        Element.Visibility = minimized ? Visibility.Hidden : Visibility.Visible;

    internal void SetZoom(double zoom)
    {
        _zoom = zoom;
        _setZoom?.Invoke(zoom);
    }

    internal static void AddServices(IServiceCollection services, bool useWindowedHost)
    {
        if (useWindowedHost)
        {
            FormsServices.AddWindowsFormsBlazorWebView(services);
#if DEBUG
            FormsServices.AddBlazorWebViewDeveloperTools(services);
#endif
        }
        else
        {
            services.AddWpfBlazorWebView();
#if DEBUG
            services.AddBlazorWebViewDeveloperTools();
#endif
        }
    }

    internal LauncherWebViewHost(bool useWindowedHost, IServiceProvider services,
        Type rootComponent, string hostPage, string userDataFolder,
        string? browserDirectory, Action<CoreWebView2> initialized)
    {
        Directory.CreateDirectory(userDataFolder);
        if (useWindowedHost)
        {
            var view = new FormsBlazor.BlazorWebView
            {
                Dock = System.Windows.Forms.DockStyle.Fill,
                BackColor = System.Drawing.Color.FromArgb(9, 12, 15),
            };
            view.WebView.DefaultBackgroundColor = view.BackColor;
            view.BlazorWebViewInitializing += (_, args) =>
            {
                args.UserDataFolder = userDataFolder;
                args.BrowserExecutableFolder = browserDirectory;
            };
            view.BlazorWebViewInitialized += (_, args) =>
            {
                _setZoom = zoom => args.WebView.ZoomFactor = zoom;
                _setZoom(_zoom);
                initialized(args.WebView.CoreWebView2);
            };
            view.RootComponents.Add(new FormsBlazor.RootComponent("#app", rootComponent, null));
            view.Services = services;
            view.HostPage = hostPage;
            _formsHost = new WindowsFormsHost { Child = view };
            Element = _formsHost;
        }
        else
        {
            _wpf = new WpfBlazor.BlazorWebView();
            _wpf.BlazorWebViewInitializing += (_, args) =>
            {
                args.UserDataFolder = userDataFolder;
                args.BrowserExecutableFolder = browserDirectory;
            };
            _wpf.BlazorWebViewInitialized += (_, args) =>
            {
                _setZoom = zoom => args.WebView.ZoomFactor = zoom;
                _setZoom(_zoom);
                initialized(args.WebView.CoreWebView2);
            };
            _wpf.RootComponents.Add(new WpfBlazor.RootComponent { Selector = "#app", ComponentType = rootComponent });
            _wpf.Services = services;
            _wpf.HostPage = hostPage;
            Element = _wpf;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _setZoom = null;
        if (_wpf is not null) await _wpf.DisposeAsync();
        _formsHost?.Dispose();
    }
}
