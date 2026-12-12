using Photino.NET;

namespace Anthology.Launcher;

internal sealed record LinuxWindowLayout(int Width, int Height, bool Compact, bool Maximized)
{
    public static LinuxWindowLayout From(LauncherSettings settings)
    {
        if (string.Equals(settings.InterfaceMode, LauncherSettings.CompactInterfaceMode, StringComparison.OrdinalIgnoreCase))
            return new(1180, 720, true, false);
        static int Dimension(double value, int minimum, int maximum, int fallback) =>
            double.IsFinite(value) ? (int)Math.Clamp(value, minimum, maximum) : fallback;
        return new(Dimension(settings.DetailedWindowWidth, 760, 7680, 1440),
            Dimension(settings.DetailedWindowHeight, 560, 4320, 900), false, settings.DetailedWindowMaximized);
    }
}

internal sealed class LinuxWindowFacade
{
    private readonly PhotinoWindow _window;
    private readonly LauncherOperationGate _gate;
    private readonly object _boundsLock = new();
    private (double Left, double Top, double Width, double Height, bool Maximized) _detailed;
    private volatile bool _created, _closed, _compact, _changingLayout;
    public static LinuxWindowFacade? Current { get; private set; }

    public LinuxWindowFacade(LauncherSettings settings, string dataRoot, LauncherOperationGate gate)
    {
        _gate = gate;
        // Photino.Native currently stores this UTF-8 path in a fixed 256-byte buffer.
        var webViewPath = Path.Combine(dataRoot, "WebView");
        if (System.Text.Encoding.UTF8.GetByteCount(webViewPath) > 240)
            throw new InvalidOperationException("ANTHOLOGY_DATA_ROOT is too long. Choose a shorter private data directory.");
        Directory.CreateDirectory(webViewPath);
        var layout = LinuxWindowLayout.From(settings);
        _compact = layout.Compact;
        _detailed = (0, 0, settings.DetailedWindowWidth, settings.DetailedWindowHeight, settings.DetailedWindowMaximized);
        _window = new PhotinoWindow()
            .SetTitle("A.N.T.H.O.L.O.G.Y / NEXT PLATFORM")
            .SetUseOsDefaultSize(false).SetSize(layout.Width, layout.Height)
            .SetMinSize(layout.Compact ? 1180 : 760, layout.Compact ? 720 : 560)
            .SetResizable(!layout.Compact).SetMaximized(layout.Maximized).Center()
            .SetIconFile(Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "anthology-logo.png"))
            .SetTemporaryFilesPath(webViewPath)
            .SetLogVerbosity(0).SetDevToolsEnabled(false).SetContextMenuEnabled(false)
            .SetGrantBrowserPermissions(false).SetFileSystemAccessEnabled(false)
            .SetWebSecurityEnabled(true).SetIgnoreCertificateErrorsEnabled(false)
            .SetMediaStreamEnabled(false).SetNotificationsEnabled(false)
            .RegisterWindowCreatedHandler((_, _) => { _created = true; CaptureFromNative(); })
            .RegisterSizeChangedHandler((_, _) => CaptureFromNative())
            .RegisterLocationChangedHandler((_, _) => CaptureFromNative())
            .RegisterMaximizedHandler((_, _) => CaptureFromNative())
            .RegisterRestoredHandler((_, _) => CaptureFromNative())
            .RegisterWindowClosingHandler((_, _) =>
            {
                if (_gate.ShouldBlockWindowClose)
                {
                    _window!.ShowMessage("A.N.T.H.O.L.O.G.Y", "Дождитесь завершения установки файлов.\nPlease wait until the file operation finishes.");
                    return true;
                }
                _closed = true;
                return false;
            });
        Current = this;
    }

    public void Run(Uri url) => _window.Load(url).WaitForClose();
    public void RequestRestart() => _window.Invoke(() => { Program.RestartRequested = true; _window.Close(); });
    public static void Detach(LinuxWindowFacade window) { if (ReferenceEquals(Current, window)) Current = null; }

    // Reads native state only on GTK's thread. Blazor receives a snapshot without a cross-thread call.
    private void CaptureFromNative()
    {
        if (!_created || _closed || _compact || _changingLayout) return;
        lock (_boundsLock)
        {
            if (_window.Maximized) _detailed.Maximized = true;
            else _detailed = (_window.Left, _window.Top, _window.Width, _window.Height, false);
        }
    }

    public (double Left, double Top, double Width, double Height, bool Maximized) CaptureDetailedWindowBounds()
    {
        lock (_boundsLock) return _detailed;
    }

    public void ApplyLauncherMode(LauncherSettings settings)
    {
        var layout = LinuxWindowLayout.From(settings);
        if (!_created || _closed || layout.Compact == _compact) return;
        // Never hold _boundsLock while Invoke waits on the native thread.
        _window.Invoke(() =>
        {
            if (_closed) return;
            _changingLayout = true;
            try
            {
                _compact = layout.Compact;
                _window.SetMaximized(false).SetResizable(true)
                    .SetMinSize(layout.Compact ? 1180 : 760, layout.Compact ? 720 : 560)
                    .SetSize(layout.Width, layout.Height).Center()
                    .SetResizable(!layout.Compact).SetMaximized(layout.Maximized);
            }
            finally { _changingLayout = false; }
            CaptureFromNative();
        });
    }

    public string[] SelectPaths(string title, string? initial, bool folder, bool multiple, string filter)
    {
        if (!_created || _closed) return [];
        string[] selected = [];
        _window.Invoke(() =>
        {
            if (_closed) return;
            selected = folder ? _window.ShowOpenFolder(title, initial, multiple)
                : _window.ShowOpenFile(title, initial, multiple, ParseFilters(filter));
        });
        return selected ?? [];
    }

    internal static (string Name, string[] Extensions)[] ParseFilters(string filter)
    {
        var parts = filter.Split('|');
        var result = new List<(string, string[])>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var extensions = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p is "*.*" or "*" ? "*" : p.TrimStart('*', '.')).ToArray();
            if (extensions.Length > 0) result.Add((parts[i], extensions));
        }
        return result.Count > 0 ? result.ToArray() : [("All files", ["*"])];
    }
}
