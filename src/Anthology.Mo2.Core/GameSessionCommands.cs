using System.Text;

namespace Anthology.Mo2.Core;

/// <summary>Independent Anomaly callback bridge. No changes to bind_stalker, axr_main or Real Chat.</summary>
public static class GameSessionCommands
{
    public const string BridgeName = "zz_anthology_launcher_preset_commands.script";
    public const string DataName = "anthology_preset_session.ltx";
    public static byte[] BridgeBytes()
    {
        using var input = typeof(GameSessionCommands).Assembly.GetManifestResourceStream("Anthology.SessionCommands.script")
            ?? throw new InvalidOperationException("Обработчик команд после загрузки мира отсутствует в лаунчере.");
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    public static void Prepare(string gameRoot, string commands, Action? prepareStartup = null,
        string? userPath = null, string? scriptsRoot = null)
    {
        var normalized = GameStartupCommands.Normalize(commands);
        var bridge = Path.Combine(scriptsRoot ?? ResolveScriptsRoot(gameRoot), BridgeName);
        GameConfigurationPresetStore.SafePath(bridge);
        var bridgeExists = File.Exists(bridge);
        if (normalized.Length == 0 && !bridgeExists) { prepareStartup?.Invoke(); return; }
        var expected = BridgeBytes();
        if (bridgeExists && (new FileInfo(bridge).Length != expected.Length
            || !File.ReadAllBytes(bridge).AsSpan().SequenceEqual(expected)))
            throw new IOException($"Обработчик автокоманд уже существует и отличается: {bridge}. Чужой или изменённый файл не перезаписан.");
        var user = userPath ?? AnomalyConfigurationManager.ResolveUserLtx(gameRoot)
            ?? throw new FileNotFoundException("Для команд после загрузки мира нужен user.ltx. Сначала запустите игру и сохраните настройки.");
        var data = Path.Combine(Path.GetDirectoryName(user)!, DataName);
        GameConfigurationPresetStore.SafePath(data);
        var dataExists = File.Exists(data);
        if (dataExists && new FileInfo(data).Length > 1024 * 1024)
            throw new InvalidDataException("Слишком большой файл команд после загрузки мира.");
        var previous = dataExists ? File.ReadAllBytes(data) : [];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var next = normalized.Length == 0 ? [] : Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback).GetBytes(normalized.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n");
        var dataChanged = false;
        var bridgeCreated = false;
        try
        {
            if (!next.AsSpan().SequenceEqual(previous))
            {
                GameConfigurationPresetStore.WriteBytes(data, next, true);
                dataChanged = true;
            }
            if (!bridgeExists && normalized.Length > 0)
            {
                GameConfigurationPresetStore.WriteBytes(bridge, expected, false);
                bridgeCreated = true;
            }
            prepareStartup?.Invoke();
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            try { if (dataChanged) GameConfigurationPresetStore.WriteBytes(data, previous, true); }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException) { errors.Add(rollback); }
            try
            {
                if (bridgeCreated)
                {
                    GameConfigurationPresetStore.SafePath(bridge);
                    // Only this call's newly created, unchanged tiny script may be removed.
                    if (File.ReadAllBytes(bridge).AsSpan().SequenceEqual(expected)) File.Delete(bridge);
                }
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException) { errors.Add(rollback); }
            if (errors.Count > 1) throw new IOException("Подготовка команд прервана; не все временные изменения удалось отменить.", new AggregateException(errors));
            throw;
        }
    }

    private static string ResolveScriptsRoot(string gameRoot)
    {
        var root = Path.GetFullPath(gameRoot);
        var aliases = new Dictionary<string, (string Root, string Add)>(StringComparer.OrdinalIgnoreCase)
        {
            ["$game_data$"] = ("$fs_root$", "gamedata"),
            ["$game_scripts$"] = ("$game_data$", "scripts"),
        };
        var fsgame = Path.Combine(root, "fsgame.ltx");
        if (File.Exists(fsgame))
        {
            GameConfigurationPresetStore.SafePath(fsgame);
            if (new FileInfo(fsgame).Length > 1024 * 1024) throw new InvalidDataException("fsgame.ltx превышает допустимый размер.");
            foreach (var raw in File.ReadLines(fsgame))
            {
                var line = raw.Split(';', 2)[0].Trim();
                var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length != 2 || !pair[0].StartsWith('$')) continue;
                var values = pair[1].Split('|', StringSplitOptions.TrimEntries);
                if (values.Length >= 3) aliases[pair[0]] = (values[2], values.Length > 3 ? values[3] : "");
            }
        }
        return Resolve("$game_scripts$", new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        string Resolve(string value, HashSet<string> visited)
        {
            if (value.Equals("$fs_root$", StringComparison.OrdinalIgnoreCase)) return root;
            if (!value.StartsWith('$')) return Path.GetFullPath(Path.Combine(root, value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
            if (visited.Count >= 16 || !visited.Add(value) || !aliases.TryGetValue(value, out var alias))
                throw new InvalidDataException("Не удалось определить папку игровых скриптов из fsgame.ltx: " + value);
            return Path.GetFullPath(Path.Combine(Resolve(alias.Root, visited), alias.Add.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
        }
    }
}
