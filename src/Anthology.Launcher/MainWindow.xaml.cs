using Microsoft.Web.WebView2.Core;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Anthology.Launcher;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The WPF window releases its browser host in OnClosed.")]
public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const double CompactWindowWidth = 1180;
    private const double CompactWindowHeight = 720;
    private const string YoutubeClientReferrer = "https://github.com/Alex020104/AnthologyLauncher";
    private static readonly string WebViewUserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "A.N.T.H.O.L.O.G.Y",
        "LauncherNext",
        "WebView2");
    private CoreWebView2? _webViewCore;
    private WineWebViewDiagnostics? _wineDiagnostics;
    private readonly LauncherWebViewHost _browserHost;
    private readonly LauncherOperationGate _operationGate;
    private readonly LauncherSettingsStore _settingsStore;
    private NativeLauncherText _nativeText = NativeLauncherLocalization.For("ru");
    private bool _compactMode;
    private bool _applyingDisplayScale;

    public MainWindow(
        LauncherOperationGate operationGate,
        LauncherSettingsStore settingsStore)
    {
        _operationGate = operationGate;
        _settingsStore = settingsStore;
        InitializeComponent();
        var wine = WineWebViewRuntime.IsWine;
        _browserHost = new LauncherWebViewHost(wine,
            (IServiceProvider)FindResource("services"), typeof(Main), "wwwroot/index.html",
            WebViewUserDataFolder, wine ? WineWebViewStartup.BrowserDirectory : null,
            LauncherWebView_OnInitialized);
        BrowserHost.Children.Add(_browserHost.Element);
        Loaded += (_, _) => ApplyDisplayScale();
        LocationChanged += (_, _) => ApplyDisplayScale();
        SizeChanged += (_, _) => ApplyDisplayScale();
        if (wine) WineWebViewStartup.Log("Selected HWND Blazor host (no WinRT composition control).");
        _settingsStore.CurrentChanged += SettingsStore_OnCurrentChanged;
        ApplyInterfaceLanguage(_settingsStore.Current.InterfaceLanguage);
        UpdateWindowStateVisuals();
    }

    private void LauncherWebView_OnInitialized(CoreWebView2 core)
    {
        _webViewCore = core;
        if (WineWebViewRuntime.IsWine) _wineDiagnostics = new WineWebViewDiagnostics(core);
        if (WineWebViewRuntime.IsWine) WineWebViewStartup.Log("HWND WebView2 controller initialized.");
        _webViewCore.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Basic;
        _webViewCore.AddWebResourceRequestedFilter(
            "https://www.youtube.com/embed/*",
            CoreWebView2WebResourceContext.Document);
        _webViewCore.AddWebResourceRequestedFilter(
            "https://www.youtube-nocookie.com/embed/*",
            CoreWebView2WebResourceContext.Document);
        _webViewCore.WebResourceRequested += YoutubePlayerResourceRequested;
        // BlazorWebView already opens target=_blank in the system browser.
        // A second NewWindowRequested subscriber launches the same URL twice,
        // even when its event args have Handled=true.
    }

    internal Task<LauncherActionResult> OpenYoutubeLoginAsync()
    {
        if (_webViewCore is null)
        {
            return Task.FromResult(new LauncherActionResult(
                false,
                _nativeText.WebProfileNotReady));
        }

        var completion = new TaskCompletionSource<LauncherActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            var loginWindow = new YoutubeLoginWindow(_webViewCore.Environment, _settingsStore)
            {
                Owner = this,
                ShowInTaskbar = false,
            };
            loginWindow.Closed += (_, _) =>
            {
                completion.TrySetResult(loginWindow.LoginCompleted
                    ? new LauncherActionResult(true, _nativeText.YoutubeLoginSaved)
                    : new LauncherActionResult(false, _nativeText.YoutubeLoginCancelled));
            };
            loginWindow.Show();
        });
        return completion.Task;
    }

    internal LauncherActionResult OpenVideoWindow(string url, string title, bool direct, double seconds)
    {
        if (_webViewCore is null) return new LauncherActionResult(false, _nativeText.WebProfileNotReady);
        new VideoPopoutWindow(_webViewCore.Environment, url, title, direct, seconds) { Owner = this }.Show();
        return new LauncherActionResult(true, "Видео открыто в отдельном окне.");
    }

    public LauncherWindowBounds CaptureDetailedWindowBounds()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height)
            : RestoreBounds;
        return new LauncherWindowBounds(
            bounds.Left,
            bounds.Top,
            Math.Max(MinWidth, bounds.Width),
            Math.Max(MinHeight, bounds.Height),
            WindowState == WindowState.Maximized);
    }

    public void ApplyLauncherMode(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ApplyInterfaceLanguage(settings.InterfaceLanguage);
        var compact = string.Equals(
            settings.InterfaceMode,
            LauncherSettings.CompactInterfaceMode,
            StringComparison.OrdinalIgnoreCase);
        _compactMode = compact;
        WindowState = WindowState.Normal;
        MaximizeButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

        if (compact)
        {
            ResizeMode = ResizeMode.NoResize;
            ApplyDisplayScale();
            CenterInWorkArea();
            UpdateWindowStateVisuals();
            return;
        }

        ResizeMode = ResizeMode.CanResize;
        MaxWidth = double.PositiveInfinity;
        MaxHeight = double.PositiveInfinity;
        MinWidth = 760;
        MinHeight = 560;
        Width = Math.Max(MinWidth, settings.DetailedWindowWidth);
        Height = Math.Max(MinHeight, settings.DetailedWindowHeight);
        if (settings.DetailedWindowLeft is null)
        {
            var area = CurrentWorkArea();
            var scale = LauncherDisplayScale.Resolve(settings.InterfaceScalePercent, area.Width, area.Height, false);
            Width = Math.Min(area.Width, Width * scale);
            Height = Math.Min(area.Height, Height * scale);
        }
        if (settings.DetailedWindowLeft is { } left
            && settings.DetailedWindowTop is { } top
            && IsVisibleOnDesktop(left, top, Width, Height))
        {
            Left = left;
            Top = top;
        }
        else
        {
            CenterInWorkArea();
        }

        if (settings.DetailedWindowMaximized)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() => WindowState = WindowState.Maximized));
        }
        UpdateWindowStateVisuals();
        ApplyDisplayScale();
    }

    private Rect CurrentWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
            return SystemParameters.WorkArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return new Rect(info.WorkArea.Left / dpi.DpiScaleX, info.WorkArea.Top / dpi.DpiScaleY,
            (info.WorkArea.Right - info.WorkArea.Left) / dpi.DpiScaleX,
            (info.WorkArea.Bottom - info.WorkArea.Top) / dpi.DpiScaleY);
    }

    private void ApplyDisplayScale()
    {
        if (_browserHost is null || _applyingDisplayScale || WindowState == WindowState.Minimized) return;
        _applyingDisplayScale = true;
        try
        {
            var area = CurrentWorkArea();
            var scale = LauncherDisplayScale.Resolve(_settingsStore.Current.InterfaceScalePercent, area.Width, area.Height, _compactMode);
            if (_compactMode)
            {
                // Preserve the compact CSS canvas; Chromium lays out text at the
                // new scale rather than stretching a bitmap of the old window.
                var width = CompactWindowWidth * scale;
                var height = (CompactWindowHeight - 40) * scale + 40;
                MaxWidth = MaxHeight = double.PositiveInfinity;
                MinWidth = MinHeight = 0;
                Width = width;
                Height = height;
                MinWidth = MaxWidth = width;
                MinHeight = MaxHeight = height;
            }
            else if (ActualWidth > 0 && ActualHeight > 40)
            {
                scale = Math.Max(.5, Math.Min(scale, Math.Min(ActualWidth / 760, (ActualHeight - 40) / 520)));
            }
            _browserHost.SetZoom(scale);
        }
        finally { _applyingDisplayScale = false; }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ApplyDisplayScale));
    }

    private void CenterInWorkArea()
    {
        var workArea = CurrentWorkArea();
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
    }

    private static bool IsVisibleOnDesktop(double left, double top, double width, double height)
    {
        if (!double.IsFinite(left)
            || !double.IsFinite(top)
            || !double.IsFinite(width)
            || !double.IsFinite(height))
        {
            return false;
        }

        var desktop = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var candidate = new Rect(left, top, width, height);
        candidate.Intersect(desktop);
        return candidate.Width >= 120 && candidate.Height >= 80;
    }

    private static void YoutubePlayerResourceRequested(
        object? sender,
        CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
            || !IsYoutubePlayerHost(uri.Host))
        {
            return;
        }

        // YouTube requires desktop WebView clients to identify the embedding app
        // with an HTTP Referer. This prevents the missing-client-identity error;
        // YouTube can still independently demand account verification.
        e.Request.Headers.SetHeader("Referer", YoutubeClientReferrer);
    }

    private static bool IsYoutubePlayerHost(string host) =>
        host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("www.youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessageHook);
    }

    private static IntPtr WindowMessageHook(
        IntPtr windowHandle,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(windowHandle, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return IntPtr.Zero;
        }

        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var workArea = monitorInfo.WorkArea;
        var monitorArea = monitorInfo.MonitorArea;
        minMaxInfo.MaxPosition.X = workArea.Left - monitorArea.Left;
        minMaxInfo.MaxPosition.Y = workArea.Top - monitorArea.Top;
        minMaxInfo.MaxSize.X = workArea.Right - workArea.Left;
        minMaxInfo.MaxSize.Y = workArea.Bottom - workArea.Top;
        minMaxInfo.MaxTrackSize = minMaxInfo.MaxSize;
        Marshal.StructureToPtr(minMaxInfo, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_OnClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestore_OnClick(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();

    private void MainWindow_OnStateChanged(object? sender, EventArgs e)
    {
        var minimized = WindowState == WindowState.Minimized;
        if (minimized && IsMouseCaptureWithin)
            Mouse.Capture(null);
        _browserHost?.SetMinimized(minimized);
        UpdateWindowStateVisuals();
        if (!minimized)
            ApplyDisplayScale();
    }

    private void MainWindow_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.F11)
        {
            return;
        }

        ToggleMaximizeRestore();
        e.Handled = true;
    }

    private void SettingsStore_OnCurrentChanged(object? sender, EventArgs e)
    {
        var language = _settingsStore.Current.InterfaceLanguage;
        if (Dispatcher.CheckAccess())
        {
            ApplyInterfaceLanguage(language);
            ApplyDisplayScale();
            return;
        }

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() => { ApplyInterfaceLanguage(language); ApplyDisplayScale(); }));
    }

    private void ApplyInterfaceLanguage(string? language)
    {
        _nativeText = NativeLauncherLocalization.For(language);
        if (MinimizeButton is null || MaximizeButton is null || CloseButton is null)
        {
            return;
        }

        MinimizeButton.ToolTip = _nativeText.Minimize;
        CloseButton.ToolTip = _nativeText.Close;
        PlatformLabel.Text = "  /  " + _nativeText.PlatformLabel;
        MaximizeButton.ToolTip = WindowState == WindowState.Maximized
            ? _nativeText.Restore
            : _nativeText.Maximize;
    }

    private void ToggleMaximizeRestore()
    {
        if (_compactMode)
        {
            return;
        }

        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateWindowStateVisuals()
    {
        if (MaximizeButton is null || WindowFrame is null || TitleBarFrame is null)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? _nativeText.Restore : _nativeText.Maximize;
        WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(10);
        TitleBarFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(10, 10, 0, 0);
    }

    private void Close_OnClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_operationGate.ShouldBlockWindowClose)
        {
            e.Cancel = true;
            return;
        }

        var closingMode = _compactMode ? LauncherSettings.CompactInterfaceMode : LauncherSettings.DetailedInterfaceMode;
        if (!_compactMode || _settingsStore.Current.InterfaceMode != closingMode)
        {
            var settings = _settingsStore.Current.Copy();
            settings.InterfaceMode = closingMode;
            if (!_compactMode)
            {
                var bounds = CaptureDetailedWindowBounds();
                settings.DetailedWindowLeft = bounds.Left;
                settings.DetailedWindowTop = bounds.Top;
                settings.DetailedWindowWidth = bounds.Width;
                settings.DetailedWindowHeight = bounds.Height;
                settings.DetailedWindowMaximized = bounds.Maximized;
            }
            try
            {
                Task.Run(() => _settingsStore.SaveInterfaceModeAsync(settings)).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException
                                               or UnauthorizedAccessException
                                               or InvalidOperationException)
            {
                // Window shutdown must continue even if the optional bounds cannot be persisted.
            }
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        if (WineWebViewRuntime.IsWine) PortProtonDiagnostics.Log("Main window closed.");
        _wineDiagnostics?.Dispose();
        _settingsStore.CurrentChanged -= SettingsStore_OnCurrentChanged;
        if (_webViewCore is not null)
        {
            _webViewCore.WebResourceRequested -= YoutubePlayerResourceRequested;
            _webViewCore = null;
        }

        base.OnClosed(e);
        await _browserHost.DisposeAsync();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr windowHandle, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitorHandle, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
    }
}

public sealed record LauncherWindowBounds(
    double Left,
    double Top,
    double Width,
    double Height,
    bool Maximized);
