using System.Diagnostics;

namespace Anthology.Launcher;

/// <summary>Keep Windows launch semantics; the Linux host routes Windows programs through its selected Proton prefix.</summary>
internal static class LauncherProcess
{
    public static Process? Start(ProcessStartInfo startInfo)
    {
#if LINUX
        return LinuxRuntime.Start(startInfo);
#else
        return Process.Start(startInfo);
#endif
    }
}
