using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Color = System.Windows.Media.Color;
using CheckBox = System.Windows.Controls.CheckBox;
using Brushes = System.Windows.Media.Brushes;

namespace Anthology.Launcher;

/// <summary>Owns its player independently of Blazor section navigation.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WebView is disposed by the Window.Closed event.")]
public sealed class VideoPopoutWindow : Window
{
    private readonly WebView2 _view = new();
    public VideoPopoutWindow(CoreWebView2Environment environment, string url, string title, bool direct, double seconds)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
            throw new ArgumentException("Недопустимый адрес видео.");
        Title = "ANTHOLOGY · " + title;
        Width = 760; Height = 480; MinWidth = 400; MinHeight = 280;
        Background = new SolidColorBrush(Color.FromRgb(13, 17, 21));
        Topmost = true;
        var panel = new DockPanel();
        var pin = new CheckBox { Content = "Поверх других окон", IsChecked = true, Margin = new Thickness(12, 8, 12, 8),
            Foreground = new SolidColorBrush(Color.FromRgb(197, 168, 106)) };
        pin.Checked += (_, _) => Topmost = true;
        pin.Unchecked += (_, _) => Topmost = false;
        DockPanel.SetDock(pin, Dock.Top);
        panel.Children.Add(pin); panel.Children.Add(_view); Content = panel;
        Loaded += async (_, _) =>
        {
            try
            {
                await _view.EnsureCoreWebView2Async(environment);
                var core = _view.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.AddWebResourceRequestedFilter("https://www.youtube.com/embed/*", CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested += (_, e) => e.Request.Headers.SetHeader("Referer", "https://github.com/Alex020104/AnthologyLauncher");
                core.NewWindowRequested += (_, e) => { e.Handled = true; LauncherBridge.OpenExternalUrl(e.Uri); };
                var start = Math.Max(0, double.IsFinite(seconds) ? seconds : 0);
                if (!direct && uri.Host == "www.youtube.com") url += "&start=" + ((int)start).ToString(CultureInfo.InvariantCulture);
                var source = WebUtility.HtmlEncode(url);
                var player = direct
                    ? $"<video id='player' src='{source}' controls autoplay playsinline></video><script>const v=document.getElementById('player');v.addEventListener('loadedmetadata',()=>{{v.currentTime={start.ToString(CultureInfo.InvariantCulture)};v.play().catch(()=>{{}});}},{{once:true}});</script>"
                    : $"<iframe src='{source}' allow='autoplay; encrypted-media; picture-in-picture; fullscreen' referrerpolicy='strict-origin-when-cross-origin' allowfullscreen></iframe>";
                core.NavigateToString("<!doctype html><html><head><meta charset='utf-8'><style>html,body{margin:0;width:100%;height:100%;background:#0d1115}video,iframe{width:100%;height:100%;border:0}</style></head><body>" + player + "</body></html>");
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Content = new TextBlock { Text = "Не удалось открыть плеер: " + exception.Message, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
            }
        };
        Closed += (_, _) => _view.Dispose();
    }
}
