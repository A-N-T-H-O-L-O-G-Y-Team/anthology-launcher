namespace Anthology.Mo2.Core;

public sealed record ConfigurationPresetSection(string Id, string Category, string? DisplayName, bool IsMcm, int Count);
public sealed record ConfigurationPresetValue(string SectionId, bool UserLtx, string Key, string Value);

/// <summary>Stable menu scopes. Config keys/values, never another player's config files.</summary>
public static class ConfigurationPresetSections
{
    public const string Commands = "commands";
    public static string Id(AnomalyConfigurationEntry entry) =>
        (entry.Kind == AnomalyConfigurationKind.Mcm ? "mcm/" : "anomaly/") + entry.Category;

    internal static IReadOnlyList<ConfigurationPresetValue> Read(byte[] user, byte[] axr, AnomalyConfigurationSnapshot snapshot)
    {
        var represented = snapshot.AnomalySettings.Concat(snapshot.McmSettings)
            .GroupBy(entry => (User: entry.StorageFormat != AnomalyConfigurationStorageFormat.SectionKeyValue,
                Key: StorageKey(entry).ToUpperInvariant()))
            .ToDictionary(g => g.Key, g => Id(g.First()));
        var result = new List<ConfigurationPresetValue>();
        foreach (var pair in CompatiblePresetSettings.ReadValues(user, true))
        {
            var section = represented.GetValueOrDefault((true, pair.Key.ToUpperInvariant()))
                ?? "anomaly/" + AnomalyConfigurationManager.ResolveConsoleMenuPath(pair.Key.Split(' ')[0]).Category;
            result.Add(new(section, true, pair.Key, pair.Value));
        }
        foreach (var pair in CompatiblePresetSettings.ReadValues(axr, false))
        {
            var parts = pair.Key.Split('\0', 2);
            if (parts.Length != 2) continue;
            var section = represented.GetValueOrDefault((false, pair.Key.ToUpperInvariant()));
            if (section is null)
            {
                var category = parts[1].Contains('/') ? parts[1].Split('/')[0] : "other";
                section = parts[0].ToLowerInvariant() switch
                {
                    "options" => "anomaly/" + category,
                    "mcm" => "mcm/" + (parts[1].Contains('/') ? category : "Общие параметры MCM"),
                    _ => null,
                };
            }
            if (section is not null) result.Add(new(section, false, pair.Key, pair.Value));
        }
        return result.OrderBy(v => v.SectionId, StringComparer.Ordinal).ThenBy(v => v.UserLtx)
            .ThenBy(v => v.Key, StringComparer.Ordinal).ToArray();
    }

    internal static IReadOnlyList<ConfigurationPresetSection> Describe(IReadOnlyList<ConfigurationPresetValue> values,
        AnomalyConfigurationSnapshot snapshot)
    {
        var names = snapshot.AnomalySettings.Concat(snapshot.McmSettings).GroupBy(Id)
            .ToDictionary(g => g.Key, g => g.Select(e => e.CategoryDisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)));
        return values.GroupBy(v => v.SectionId).Select(g => new ConfigurationPresetSection(g.Key,
            g.Key[(g.Key.IndexOf('/') + 1)..], names.GetValueOrDefault(g.Key), g.Key.StartsWith("mcm/", StringComparison.Ordinal), g.Count()))
            .OrderBy(s => s.IsMcm).ThenBy(s => s.DisplayName ?? s.Category, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string StorageKey(AnomalyConfigurationEntry entry) => entry.StorageFormat switch
    {
        AnomalyConfigurationStorageFormat.SectionKeyValue => entry.StorageSection + "\0" + (entry.StorageKey ?? entry.Key),
        AnomalyConfigurationStorageFormat.KeyboardBinding => (entry.StorageKey ?? entry.Key).Replace('/', ' '),
        _ => entry.StorageKey ?? entry.Key,
    };
}
