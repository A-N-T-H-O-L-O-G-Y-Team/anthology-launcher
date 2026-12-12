using Microsoft.Web.WebView2.Core;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;

namespace Anthology.Launcher;

public partial class YoutubeLoginWindow : Window
{
    private const string YoutubeLoginUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F";
    private readonly CoreWebView2Environment _environment;
    private readonly LauncherSettingsStore _settingsStore;
    private NativeLauncherText _text = NativeLauncherLocalization.For("ru");
    private LoginStatusKind _statusKind = LoginStatusKind.Initial;
    private string? _statusDetail;
    private bool _initialized;

    public bool LoginCompleted { get; private set; }

    public YoutubeLoginWindow(
        CoreWebView2Environment environment,
        LauncherSettingsStore settingsStore)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        InitializeComponent();
        _settingsStore.CurrentChanged += SettingsStore_OnCurrentChanged;
        ApplyInterfaceLanguage(_settingsStore.Current.InterfaceLanguage);
        Loaded += YoutubeLoginWindow_OnLoaded;
    }

    private async void YoutubeLoginWindow_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            SetLoginStatus(LoginStatusKind.Starting);
            await YoutubeWebView.EnsureCoreWebView2Async(_environment)
                .WaitAsync(TimeSpan.FromSeconds(20));
            if (YoutubeWebView.CoreWebView2 is null)
            {
                SetLoginStatus(LoginStatusKind.BrowserProfileUnavailable);
                return;
            }

            YoutubeWebView.CoreWebView2.NavigationCompleted += YoutubeWebView_OnNavigationCompleted;
            YoutubeWebView.CoreWebView2.NewWindowRequested += YoutubeWebView_OnNewWindowRequested;
            SetLoginStatus(LoginStatusKind.OpeningAccounts);
            YoutubeWebView.CoreWebView2.Navigate(YoutubeLoginUrl);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException or TimeoutException)
        {
            SetLoginStatus(LoginStatusKind.OpenLoginFailed, exception.Message);
        }
    }

    private async void YoutubeWebView_OnNavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            SetLoginStatus(LoginStatusKind.PageLoadFailed, e.WebErrorStatus.ToString());
            return;
        }

        try
        {
            var cookies = await YoutubeWebView.CoreWebView2.CookieManager.GetCookiesAsync("https://www.youtube.com");
            var signedIn = cookies.Any(cookie => cookie.Name is "SAPISID" or "__Secure-3PAPISID" or "LOGIN_INFO" or "SID");
            CompleteButton.IsEnabled = signedIn;
            SetLoginStatus(signedIn
                ? LoginStatusKind.ProfileDetected
                : LoginStatusKind.SignInThenConfirm);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
            SetLoginStatus(LoginStatusKind.ProfileCheckUnavailable, exception.Message);
        }
    }

    private void SettingsStore_OnCurrentChanged(object? sender, EventArgs e)
    {
        var language = _settingsStore.Current.InterfaceLanguage;
        if (Dispatcher.CheckAccess())
        {
            ApplyInterfaceLanguage(language);
            return;
        }

        _ = Dispatcher.BeginInvoke(new Action(() => ApplyInterfaceLanguage(language)));
    }

    private void ApplyInterfaceLanguage(string? language)
    {
        _text = NativeLauncherLocalization.For(language);
        Title = _text.YoutubeWindowTitle;
        BackButton.Content = _text.Back;
        ForwardButton.Content = _text.Forward;
        YoutubeButton.Content = _text.Youtube;
        LoginHeading.Text = _text.YoutubeLoginHeading;
        CredentialsSafetyNotice.Text = _text.CredentialsSafetyNotice;
        CookiesPersistenceNotice.Text = _text.CookiesPersistenceNotice;
        CompleteButton.Content = _text.CompleteLogin;
        RenderLoginStatus();
    }

    private void SetLoginStatus(LoginStatusKind statusKind, string? detail = null)
    {
        _statusKind = statusKind;
        _statusDetail = detail;
        RenderLoginStatus();
    }

    private void RenderLoginStatus()
    {
        LoginStatus.Text = _statusKind switch
        {
            LoginStatusKind.Starting => _text.StartingSecureProfile,
            LoginStatusKind.BrowserProfileUnavailable => _text.BrowserProfileUnavailable,
            LoginStatusKind.OpeningAccounts => _text.OpeningAccounts,
            LoginStatusKind.OpenLoginFailed => FormatStatus(_text.OpenLoginFailedFormat),
            LoginStatusKind.PageLoadFailed => FormatStatus(_text.PageLoadFailedFormat),
            LoginStatusKind.ProfileDetected => _text.YoutubeProfileDetected,
            LoginStatusKind.SignInThenConfirm => _text.SignInThenConfirm,
            LoginStatusKind.ProfileCheckUnavailable => FormatStatus(_text.ProfileCheckUnavailableFormat),
            _ => _text.OpenSecureGooglePage,
        };
        LoginStatus.Foreground = _statusKind == LoginStatusKind.ProfileDetected
            ? System.Windows.Media.Brushes.LightGreen
            : System.Windows.Media.Brushes.Gray;
    }

    private string FormatStatus(string format) =>
        string.Format(CultureInfo.CurrentCulture, format, _statusDetail ?? string.Empty);

    private void YoutubeWebView_OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        YoutubeWebView.CoreWebView2.Navigate(e.Uri);
    }

    private void Back_OnClick(object sender, RoutedEventArgs e)
    {
        if (YoutubeWebView.CanGoBack)
        {
            YoutubeWebView.GoBack();
        }
    }

    private void Forward_OnClick(object sender, RoutedEventArgs e)
    {
        if (YoutubeWebView.CanGoForward)
        {
            YoutubeWebView.GoForward();
        }
    }

    private void Youtube_OnClick(object sender, RoutedEventArgs e) =>
        YoutubeWebView.CoreWebView2?.Navigate("https://www.youtube.com/");

    private void Complete_OnClick(object sender, RoutedEventArgs e)
    {
        LoginCompleted = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _settingsStore.CurrentChanged -= SettingsStore_OnCurrentChanged;
        if (YoutubeWebView.CoreWebView2 is not null)
        {
            YoutubeWebView.CoreWebView2.NavigationCompleted -= YoutubeWebView_OnNavigationCompleted;
            YoutubeWebView.CoreWebView2.NewWindowRequested -= YoutubeWebView_OnNewWindowRequested;
        }
        YoutubeWebView.Dispose();
        base.OnClosed(e);
    }

    private enum LoginStatusKind
    {
        Initial,
        Starting,
        BrowserProfileUnavailable,
        OpeningAccounts,
        OpenLoginFailed,
        PageLoadFailed,
        ProfileDetected,
        SignInThenConfirm,
        ProfileCheckUnavailable,
    }
}
