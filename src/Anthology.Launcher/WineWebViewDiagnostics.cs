using Microsoft.Web.WebView2.Core;

namespace Anthology.Launcher;

internal sealed class WineWebViewDiagnostics : IDisposable
{
    private readonly CoreWebView2 _core;
    internal WineWebViewDiagnostics(CoreWebView2 core)
    {
        _core = core;
        _core.NavigationCompleted += NavigationCompleted;
        _core.ProcessFailed += ProcessFailed;
    }

    private static void NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args) =>
        PortProtonDiagnostics.Log("WebView navigation completed: success=" + args.IsSuccess + "; error=" + args.WebErrorStatus);

    private static void ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args) =>
        PortProtonDiagnostics.Log("WebView process failure: kind=" + args.ProcessFailedKind
            + "; reason=" + args.Reason + "; exit=" + args.ExitCode);

    public void Dispose()
    {
        _core.NavigationCompleted -= NavigationCompleted;
        _core.ProcessFailed -= ProcessFailed;
    }
}
