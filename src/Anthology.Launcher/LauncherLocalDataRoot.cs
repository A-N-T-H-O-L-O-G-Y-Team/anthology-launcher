using System.IO;
using System.Text;

namespace Anthology.Launcher;

/// <summary>Machine-local opt-out from storing personal data in a public project.</summary>
public static class LauncherLocalDataRoot
{
    public const string MarkerFileName = "local-data-root.txt";

    public static string? TryResolveOverride(string deploymentRoot)
    {
        var deployment = Path.TrimEndingDirectorySeparator(Path.GetFullPath(deploymentRoot));
        var marker = Path.Combine(deployment, "Update", MarkerFileName);
        try { _ = File.GetAttributes(marker); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        AssertNoReparsePoint(marker);
        var markerInfo = new FileInfo(marker);
        if (!markerInfo.Exists || markerInfo.Length > 4096)
            throw new InvalidDataException("Local data-root marker must be a regular UTF-8 file of at most 4 KiB.");
        var value = File.ReadAllText(marker, new UTF8Encoding(false, true)).Trim();
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':'
            || value[2] is not ('\\' or '/') || value.AsSpan(2).Contains(':')
            || value.Any(character => char.IsControl(character) || "<>\"|?*".Contains(character))
            || value[3..].Split(['\\', '/']).Any(segment => segment.EndsWith('.') || segment.EndsWith(' ')))
            throw new InvalidDataException("Local data-root marker requires one absolute local drive path; UNC/device paths are forbidden.");
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (target.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target)!), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local data root cannot be a drive root.");
        var game = Directory.GetParent(deployment)?.FullName
                   ?? throw new InvalidDataException("Launcher deployment has no game parent.");
        var publicProject = Directory.GetParent(game)?.FullName
                            ?? throw new InvalidDataException("Launcher deployment has no project parent.");
        var projectPrefix = Path.TrimEndingDirectorySeparator(publicProject) + Path.DirectorySeparatorChar;
        if (target.Equals(publicProject, StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local data root must be outside the entire public game/MO2 project.");
        if (File.Exists(target)) throw new InvalidDataException("Local data root cannot name a file.");
        AssertNoReparsePoint(target);
        return target;
    }

    private static void AssertNoReparsePoint(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Local data-root marker or destination traverses a reparse point.");
        }
    }
}
