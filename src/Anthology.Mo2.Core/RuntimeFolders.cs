namespace Anthology.Mo2.Core;

public sealed record OverwriteCleanupResult(int Files, string? BackupPath);

public static class RuntimeFolders
{
    public static string GameData(string gameRoot, string folder, string? mo2Root = null)
    {
        if (folder is not ("logs" or "savedgames")) throw new ArgumentException("Unknown game folder", nameof(folder));
        var game = Path.GetFullPath(gameRoot);
        var user = AnomalyConfigurationManager.ResolveUserLtx(game, mustExist: false)!;
        var path = Path.Combine(Path.GetDirectoryName(user)!, folder);
        // MO2 may redirect runtime logs to overwrite. Saves retain their explicit game path.
        if (folder == "logs" && !string.IsNullOrWhiteSpace(mo2Root))
        {
            var relative = Path.GetRelativePath(game, path);
            if (IsInside(game, path))
            {
                var overlay = Path.Combine(Overwrite(mo2Root), relative);
                if (Directory.Exists(overlay) && Directory.EnumerateFiles(overlay).Any()) path = overlay;
            }
        }
        GameConfigurationPresetStore.SafePath(path);
        return path;
    }

    public static string Overwrite(string mo2Root) => Path.GetFullPath(
        GameConfigurationFiles.ResolveDirectory(Path.GetFullPath(mo2Root), "overwrite_directory", "overwrite"));

    public static OverwriteCleanupResult ClearOverwrite(string mo2Root, string gameRoot)
    {
        var root = Path.GetFullPath(mo2Root);
        if (!Directory.Exists(root) || !Directory.Exists(gameRoot)) throw new DirectoryNotFoundException("Каталог игры или MO2 не найден.");
        var target = Overwrite(root);
        var backupRoot = Path.Combine(root, ".anthology-overwrite-backups");
        var protectedPaths = new[] { root, Path.GetFullPath(gameRoot),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            GameConfigurationFiles.ResolveDirectory(root, "mod_directory", "mods"),
            GameConfigurationFiles.ResolveDirectory(root, "profiles_directory", "profiles"),
            GameConfigurationFiles.ResolveDirectory(root, "download_directory", "downloads"), backupRoot,
            Path.GetDirectoryName(AnomalyConfigurationManager.ResolveUserLtx(gameRoot, mustExist: false)!)!,
            Path.Combine(gameRoot, "gamedata"), Path.Combine(gameRoot, "db"), Path.Combine(gameRoot, "bin"),
            Path.Combine(gameRoot, "AnthologyLauncher"),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
        if (Path.GetPathRoot(target) == Path.TrimEndingDirectorySeparator(target)
            || protectedPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => Same(target, p) || IsInside(target, p))
            || protectedPaths.Skip(3).Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => IsInside(p, target)))
            throw new IOException("Небезопасный путь overwrite: очистка отменена.");
        GameConfigurationPresetStore.SafePath(target);
        GameConfigurationPresetStore.SafePath(backupRoot);
        if (!Directory.Exists(target)) return new(0, null);
        var entries = Directory.GetFileSystemEntries(target);
        if (entries.Length == 0) return new(0, null);
        var files = 0;
        var pending = new Stack<string>(); pending.Push(target);
        while (pending.TryPop(out var directory))
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Ссылки внутри overwrite: очистка отменена.");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(entry); else files++;
            }
        var backup = Path.Combine(backupRoot, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var entry in entries)
            {
                GameConfigurationPresetStore.SafePath(entry);
                var destination = Path.Combine(backup, Path.GetFileName(entry));
                Move(entry, destination);
                moved.Add((entry, destination));
            }
        }
        catch
        {
            foreach (var item in moved.AsEnumerable().Reverse()) Move(item.To, item.From);
            throw;
        }
        return new(files, backup);
    }

    private static void Move(string source, string destination)
    {
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }
    private static bool Same(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))
        .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    private static bool IsInside(string root, string path) => Path.GetFullPath(path).StartsWith(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
