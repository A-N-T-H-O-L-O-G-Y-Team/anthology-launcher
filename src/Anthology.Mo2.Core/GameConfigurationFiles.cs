namespace Anthology.Mo2.Core;

/// <summary>The loose files actually visible to Anomaly, with MO2's overwrite last.
/// Mod-owned defaults are read-only; player overrides are written into overwrite.</summary>
public sealed record GameConfigurationFiles(string? UserSource, string? UserTarget,
    string? AxrSource, string? AxrTarget, string? Mo2Root, string? Profile)
{
    public static string AxrRelativePath => Path.Combine("gamedata", "configs", "axr_options.ltx");

    public static GameConfigurationFiles Resolve(string gameRoot, string? mo2Root = null, string? profile = null)
    {
        var game = Path.GetFullPath(gameRoot);
        var user = AnomalyConfigurationManager.ResolveUserLtx(game);
        var axr = Path.Combine(game, AxrRelativePath);
        string? axrSource = File.Exists(axr) ? axr : null;
        if (string.IsNullOrWhiteSpace(mo2Root)) return new(user, user, axrSource, axrSource, null, null);
        var root = Path.GetFullPath(mo2Root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Каталог MO2 не найден: " + root);
        var selected = ResolveProfile(root, profile);
        var mods = ResolveDirectory(root, "mod_directory", "mods");
        var overwrite = ResolveDirectory(root, "overwrite_directory", "overwrite");
        var overlays = Directory.Exists(mods)
            ? McmConfigurationMetadataCatalog.ResolveActiveModRoots(root, mods, selected).ToList() : [];
        overlays.Add(overwrite);
        foreach (var overlay in overlays)
        {
            var candidate = Path.Combine(overlay, AxrRelativePath);
            if (File.Exists(candidate)) axrSource = candidate;
        }
        var userSource = user;
        var userTarget = user;
        var userLocation = user ?? AnomalyConfigurationManager.ResolveUserLtx(game, mustExist: false);
        if (userLocation is not null)
        {
            var relative = Path.GetRelativePath(game, userLocation);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                foreach (var overlay in overlays)
                {
                    var candidate = Path.Combine(overlay, relative);
                    if (!File.Exists(candidate)) continue;
                    userSource = candidate;
                    userTarget = Path.Combine(overwrite, relative);
                }
        }
        foreach (var path in new[] { userSource, userTarget, axrSource, Path.Combine(overwrite, AxrRelativePath) }.OfType<string>())
            GameConfigurationPresetStore.SafePath(path);
        return new(userSource, userTarget, axrSource, Path.Combine(overwrite, AxrRelativePath), root, selected);
    }

    internal static string? ResolveProfile(string root, string? preferred)
    {
        var selected = string.IsNullOrWhiteSpace(preferred) ? ReadSetting(root, "selected_profile") : preferred;
        if (string.IsNullOrWhiteSpace(selected)) return null;
        var directory = McmConfigurationMetadataCatalog.ResolveNamedChildDirectory(Path.Combine(root, "profiles"), selected);
        if (directory is not null && File.Exists(Path.Combine(directory, "modlist.txt"))) return Path.GetFileName(directory);
        if (!string.IsNullOrWhiteSpace(preferred))
            throw new DirectoryNotFoundException("Профиль MO2 не найден: " + selected);
        return null;
    }

    internal static string ResolveDirectory(string root, string key, string fallback)
    {
        var configured = ReadSetting(root, key);
        var basePath = ReadSetting(root, "base_directory");
        var baseRoot = string.IsNullOrWhiteSpace(basePath) ? root : Expand(basePath, root);
        return string.IsNullOrWhiteSpace(configured) ? Path.Combine(baseRoot, fallback) : Expand(configured, baseRoot);

        static string Expand(string value, string baseRoot) => Path.GetFullPath(Path.Combine(baseRoot,
            value.Replace("%BASE_DIR%", baseRoot, StringComparison.OrdinalIgnoreCase)
                .Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
    }

    private static string? ReadSetting(string root, string key)
    {
        var ini = Path.Combine(root, "ModOrganizer.ini");
        if (!File.Exists(ini)) return null;
        var section = "";
        foreach (var raw in File.ReadLines(ini))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { section = line.Trim('[', ']'); continue; }
            if (section.Length > 0 && !section.Equals("General", StringComparison.OrdinalIgnoreCase)
                && !section.Equals("Settings", StringComparison.OrdinalIgnoreCase)) continue;
            var split = line.IndexOf('=');
            if (split <= 0 || !line[..split].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            return Mo2ProfileManager.DecodeQtByteArray(line[(split + 1)..].Trim().Trim('"'));
        }
        return null;
    }
}
