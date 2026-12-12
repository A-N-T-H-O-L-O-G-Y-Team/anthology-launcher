using System.Text;
using System.Text.RegularExpressions;

namespace Anthology.Mo2.Core;

/// <summary>Presets supply values, while the player's generated files supply the schema and encoding.</summary>
public static class CompatiblePresetSettings
{
    private static readonly HashSet<string> LocalCommands = new(StringComparer.OrdinalIgnoreCase)
        { "vid_mode", "vid_monitor", "vid_fullscreen", "vid_windowed", "renderer", "snd_device", "rs_refresh_60hz" };

    public static byte[] Merge(byte[] current, byte[] preset, bool userLtx)
    {
        return MergeValues(current, ReadValues(preset, userLtx), userLtx);
    }

    internal static IReadOnlyDictionary<string, string> ReadValues(byte[] bytes, bool userLtx)
    {
        var (saved, _, _) = Decode(bytes);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var line in Regex.Split(saved, "\r\n|\n|\r"))
            if (Parse(line, userLtx, ref section) is { } entry && !IsLocalSetting(entry.Key, userLtx)) values[entry.Key] = entry.Value;
        return values;
    }

    internal static byte[] MergeValues(byte[] current, IReadOnlyDictionary<string, string> values, bool userLtx)
    {
        var (text, encoding, bom) = Decode(current);
        var section = "";
        var merged = Regex.Replace(text, @"[^\r\n]+", match =>
        {
            var entry = Parse(match.Value, userLtx, ref section);
            if (entry is null || !values.TryGetValue(entry.Value.Key, out var value)) return match.Value;
            if (IsLocalSetting(entry.Value.Key, userLtx)) return match.Value;
            return match.Value[..entry.Value.ValueStart] + value + match.Value[entry.Value.ValueEnd..];
        });
        return bom.Concat(encoding.GetBytes(merged)).ToArray();
    }

    private static bool IsLocalSetting(string key, bool user) => user ? LocalCommands.Contains(key)
        : key.StartsWith("options\0", StringComparison.OrdinalIgnoreCase)
            && LocalCommands.Contains(key[(Math.Max(key.LastIndexOf('/'), key.IndexOf('\0')) + 1)..]);

    private static (string Key, string Value, int ValueStart, int ValueEnd)? Parse(string line, bool user,
        ref string section)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!user && trimmed.StartsWith('['))
        {
            var end = trimmed.IndexOf(']');
            if (end > 1) section = trimmed[1..end].Trim();
            return null;
        }
        var match = user ? Regex.Match(line, @"^\s*(\S+)\s+(.+)$")
            : Regex.Match(line, @"^\s*([^=]+?)\s*=\s*(.*)$");
        if (!match.Success) return null;
        var name = match.Groups[1].Value.Trim();
        var valueGroup = match.Groups[2];
        var offset = valueGroup.Index;
        var value = valueGroup.Value;
        if (user && name.Equals("bind_console", StringComparison.OrdinalIgnoreCase)) return null;
        if (user && (name.Equals("bind", StringComparison.OrdinalIgnoreCase) || name.Equals("bind_sec", StringComparison.OrdinalIgnoreCase)))
        {
            var split = value.IndexOfAny([' ', '\t']);
            if (split <= 0) return null;
            name += " " + value[..split];
            offset += split;
            value = value[split..];
        }
        while (value.Length > 0 && char.IsWhiteSpace(value[0])) { value = value[1..]; offset++; }
        var comment = CommentStart(value);
        if (comment >= 0) value = value[..comment];
        value = value.TrimEnd();
        return (user ? name : section + "\0" + name, value, offset, offset + value.Length);
    }

    private static int CommentStart(string value)
    {
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '"') quoted = !quoted;
            else if (value[i] == ';' && !quoted) return i;
        }
        return -1;
    }

    private static (string Text, Encoding Encoding, byte[] Bom) Decode(byte[] bytes)
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) })
        {
            var bom = encoding.GetPreamble();
            if (bytes.AsSpan().StartsWith(bom)) return (encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length), encoding, bom);
        }
        try { var utf8 = new UTF8Encoding(false, true); return (utf8.GetString(bytes), utf8, []); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var legacy = Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return (legacy.GetString(bytes), legacy, []);
        }
    }
}
