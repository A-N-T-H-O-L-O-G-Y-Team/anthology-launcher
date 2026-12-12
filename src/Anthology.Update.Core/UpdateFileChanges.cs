using Anthology.Contracts;

namespace Anthology.Update.Core;

public sealed record UpdateFileChanges(IReadOnlyList<string> Added, IReadOnlyList<string> Replaced,
    IReadOnlyList<string> Deleted)
{
    public static UpdateFileChanges Empty { get; } = new([], [], []);

    public static bool IsLauncherPath(string path)
    {
        var normalized = PathSafety.NormalizeRelativePath(path);
        return normalized.Equals("AnomalyLauncher.exe", StringComparison.OrdinalIgnoreCase)
              || normalized.Equals("AnomalyLauncher.sh", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("AnthologyLauncher", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("AnthologyLauncher/", StringComparison.OrdinalIgnoreCase);
    }

    public static UpdateFileChanges Create(UpdateCheckResult check, IReadOnlyDictionary<string, string> roots)
    {
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var update in check.Packages.Where(item => item.UpdateAvailable
                     && item.Package.Kind != PackageKind.Launcher))
        {
            var package = update.Package;
            if (!roots.TryGetValue(package.InstallRoot, out var root) || string.IsNullOrWhiteSpace(root)) continue;
            foreach (var path in update.RepairFiles ?? package.GetFilePaths())
            {
                if (IsLauncherPath(path)) continue;
                var display = package.InstallRoot + "/" + PathSafety.NormalizeRelativePath(path);
                (File.Exists(PathSafety.ResolveUnderRoot(root, path)) ? replaced : added).Add(display);
            }
            if (update.RepairRequired) continue;
            foreach (var path in package.DeletedFiles ?? [])
                if (!IsLauncherPath(path)) deleted.Add(package.InstallRoot + "/" + path);
            foreach (var path in package.DeletedDirectories ?? [])
                if (!IsLauncherPath(path)) deleted.Add(package.InstallRoot + "/" + path + "/ [папка]");
        }
        return new(added.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            replaced.Order(StringComparer.OrdinalIgnoreCase).ToArray(), deleted.Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
