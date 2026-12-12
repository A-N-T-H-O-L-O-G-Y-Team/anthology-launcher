using System.Globalization;

namespace Anthology.Mo2.Core;

public sealed record AnomalyGraphicsPreset(string Id, string Name, IReadOnlyDictionary<string, string> Values);

/// <summary>Reads the presets shipped with this installation, including active MO2 overrides.</summary>
public static class AnomalyGraphicsPresets
{
    private static readonly (string Id, string Name)[] Names =
    [ ("video_minimum", "Минимальные"), ("video_low", "Низкие"), ("video_default", "Средние"),
      ("video_high", "Высокие"), ("video_extreme", "Максимальные") ];

    public static IReadOnlyList<AnomalyGraphicsPreset> Load(string? gameRoot, string? mo2Root,
        McmConfigurationMetadataCatalog metadata, string? profile = null)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return [];
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in McmConfigurationMetadataCatalog.EnumerateDatabaseArchives(gameRoot))
        {
            try
            {
                using var reader = new XRayDatabaseReader(archive);
                foreach (var item in Names)
                {
                    var entry = reader.Entries.LastOrDefault(e => e.Name.Equals(
                        $"configs\\presets\\{item.Id}.ltx", StringComparison.OrdinalIgnoreCase));
                    if (entry is not null) assets[item.Id] = System.Text.Encoding.UTF8.GetString(reader.Read(entry));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        LoadLoose(gameRoot);
        if (!string.IsNullOrWhiteSpace(mo2Root) && Directory.Exists(mo2Root))
        {
            var modsRoot = GameConfigurationFiles.ResolveDirectory(mo2Root, "mod_directory", "mods");
            if (Directory.Exists(modsRoot))
                foreach (var mod in McmConfigurationMetadataCatalog.ResolveActiveModRoots(mo2Root, modsRoot, profile)) LoadLoose(mod);
            LoadLoose(GameConfigurationFiles.ResolveDirectory(mo2Root, "overwrite_directory", "overwrite"));
        }

        return Names.Where(n => assets.ContainsKey(n.Id)).Select(n =>
            new AnomalyGraphicsPreset(n.Id, n.Name, Parse(assets[n.Id], metadata))).Where(p => p.Values.Count > 0).ToArray();

        void LoadLoose(string root)
        {
            foreach (var item in Names)
            {
                var path = Path.Combine(root, "gamedata", "configs", "presets", item.Id + ".ltx");
                if (File.Exists(path)) assets[item.Id] = File.ReadAllText(path);
            }
        }
    }

    private static Dictionary<string, string> Parse(string text, McmConfigurationMetadataCatalog metadata)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var clean = line.Split(';', 2)[0].Trim();
            var split = clean.IndexOf('=');
            if (split < 1) continue;
            var key = clean[..split].Trim();
            if (!key.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) continue;
            var value = clean[(split + 1)..].Trim();
            if (value.Length == 0 || value.Any(char.IsControl)) continue;
            values[key] = value;
            var command = metadata.ResolveAnomalyCommand(key);
            if (!string.IsNullOrWhiteSpace(command)) values.TryAdd(command, value);
        }
        return values;
    }

    public static int Stage(AnomalyGraphicsPreset preset, AnomalyConfigurationSnapshot snapshot)
    {
        var count = 0;
        foreach (var entry in snapshot.AnomalySettings)
            if (TryGetValue(preset, entry, out var value)) { entry.Value = value; count++; }
        return count;
    }

    public static string? Detect(AnomalyConfigurationSnapshot snapshot) => snapshot.GraphicsPresets.FirstOrDefault(p =>
    {
        var count = 0;
        foreach (var entry in snapshot.AnomalySettings)
        {
            if (!TryGetValue(p, entry, out var expected)) continue;
            count++;
            if (!EqualValue(expected, entry.Value)) return false;
        }
        return count > 0;
    })?.Id;

    private static bool TryGetValue(AnomalyGraphicsPreset preset, AnomalyConfigurationEntry entry, out string value)
    {
        value = "";
        if (!preset.Values.TryGetValue(entry.Key, out var raw)) return false;
        // Same bool conversion as ui_options.Callback_Preset, retaining the engine's on/off syntax.
        if (raw is "true" or "false" && entry.IsBoolean)
            value = entry.Value is "on" or "off" ? (raw == "true" ? "on" : "off")
                : entry.Value is "0" or "1" ? (raw == "true" ? "1" : "0") : raw;
        else value = raw;
        return true;
    }

    private static bool EqualValue(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase)
        || double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
           && double.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && Math.Abs(a - b) < 0.00001;
}
