namespace Anthology.Launcher;

// Sizes are device-independent: Windows DPI scaling is already applied by WPF/WebView2.
public static class LauncherDisplayScale
{
    public static double Resolve(int percent, double workWidth, double workHeight, bool compact)
    {
        var desired = percent == 0
            ? Math.Clamp(Math.Round(workHeight / 1040 * 4) / 4, 1, 3)
            : Math.Clamp(percent / 100.0, 1, 3);
        if (compact)
            desired = Math.Min(desired, Math.Min((workWidth - 24) / 1180, (workHeight - 62) / 680));
        return Math.Clamp(desired, .5, 3);
    }
}
