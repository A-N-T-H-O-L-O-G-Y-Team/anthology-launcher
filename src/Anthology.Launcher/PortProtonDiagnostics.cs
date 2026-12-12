using System.Globalization;
using System.IO;

namespace Anthology.Launcher;

internal static class PortProtonDiagnostics
{
    private static readonly object Gate = new();
    internal static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "A.N.T.H.O.L.O.G.Y", "LauncherNext", "Logs", "portproton-startup.log");

    internal static void Log(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = LogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Keep just one preceding log, never an unbounded crash history.
                if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                var line = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                    + " [pid " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "] "
                    + message[..Math.Min(message.Length, 32768)] + Environment.NewLine;
                using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(output);
                writer.Write(line);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static string DescribeExit(int code) =>
        $"Launcher process exited: {code.ToString(CultureInfo.InvariantCulture)} (0x{unchecked((uint)code):X8}).";
}
