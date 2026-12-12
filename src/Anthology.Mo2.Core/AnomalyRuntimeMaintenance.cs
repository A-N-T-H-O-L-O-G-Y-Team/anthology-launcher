namespace Anthology.Mo2.Core;

/// <summary>
/// Performs the small, deterministic cleanup steps required immediately before
/// launching Anomaly.
/// </summary>
public static class AnomalyRuntimeMaintenance
{
    public static int ClearShaderCache(string gameRoot, string? mo2Root = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        var fullGameRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        var user = AnomalyConfigurationManager.ResolveUserLtx(fullGameRoot, mustExist: false)!;
        var cacheRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(user)!, "shaders_cache"));
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { cacheRoot };
        var relative = Path.GetRelativePath(fullGameRoot, cacheRoot);
        if (!string.IsNullOrWhiteSpace(mo2Root) && Directory.Exists(mo2Root)
            && !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            targets.Add(Path.GetFullPath(Path.Combine(
                GameConfigurationFiles.ResolveDirectory(Path.GetFullPath(mo2Root), "overwrite_directory", "overwrite"), relative)));
        }
        // Validate every target and descendant before removing anything. In particular,
        // do not follow a junction/symlink into game data or another user's directory.
        var files = new List<string>();
        foreach (var target in targets)
        {
            if (Path.GetFileName(target) != "shaders_cache") throw new IOException("Недопустимый путь кэша шейдеров");
            GameConfigurationPresetStore.SafePath(target);
            if (!Directory.Exists(target)) continue;
            var pending = new Stack<string>();
            pending.Push(target);
            while (pending.TryPop(out var directory))
                foreach (var item in Directory.EnumerateFileSystemEntries(directory))
                {
                    var attributes = File.GetAttributes(item);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Ссылки внутри кэша шейдеров не поддерживаются");
                    if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(item);
                    else files.Add(item);
                }
        }
        foreach (var file in files)
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        foreach (var target in targets)
        {
            GameConfigurationPresetStore.SafePath(target);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
        Directory.CreateDirectory(cacheRoot);
        return files.Count;
    }
}
