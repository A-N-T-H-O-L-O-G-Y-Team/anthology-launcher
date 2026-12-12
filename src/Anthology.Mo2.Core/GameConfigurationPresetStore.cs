using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anthology.Mo2.Core;

public sealed record GameConfigurationPresetInfo(string Id, string Name, DateTimeOffset UpdatedAt, long Size,
    string ConsoleCommands = "", string SessionConsoleCommands = "", IReadOnlyList<string>? Sections = null);

/// <summary>Scoped player presets; byte-exact copies are retained only for legacy compatibility and rollback.</summary>
public sealed class GameConfigurationPresetStore(string libraryRoot, string? mo2Root = null, string? profile = null)
{
    private const int MaximumFileBytes = 8 * 1024 * 1024;
    private readonly string _root = Path.GetFullPath(libraryRoot);
    private readonly string? _mo2Root = string.IsNullOrWhiteSpace(mo2Root) ? null : Path.GetFullPath(mo2Root);
    private readonly string? _profile = string.IsNullOrWhiteSpace(mo2Root) ? null : GameConfigurationFiles.ResolveProfile(Path.GetFullPath(mo2Root), profile);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public IReadOnlyList<GameConfigurationPresetInfo> List(string? gameRoot = null)
    {
        if (!Directory.Exists(_root)) return [];
        SafePath(_root);
        return Directory.EnumerateFiles(_root, "*.json", SearchOption.TopDirectoryOnly)
            .Select(Read).Where(p => gameRoot is null || string.IsNullOrEmpty(p.GameKey) || p.GameKey == GameKey(gameRoot))
            .Select(Info).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public IReadOnlyList<ConfigurationPresetSection> AvailableSections(string gameRoot)
    {
        var files = Targets(gameRoot);
        var snapshot = AnomalyConfigurationManager.Load(gameRoot, _mo2Root, _profile);
        var values = ConfigurationPresetSections.Read(ReadBytes(files.UserSource!, MaximumFileBytes),
            ReadBytes(files.AxrSource!, MaximumFileBytes), snapshot);
        return ConfigurationPresetSections.Describe(values, snapshot);
    }

    public GameConfigurationPresetInfo CreateSections(string name, string gameRoot, IReadOnlyCollection<string> sections,
        string? commands = null, string? sessionCommands = null)
    {
        ValidateName(name);
        var data = CaptureSections(name.Trim(), gameRoot, sections, commands, sessionCommands);
        WritePreset(PresetPath(data.Id), data, false);
        RememberActive(data.Id, gameRoot);
        return Info(data);
    }

    public GameConfigurationPresetInfo ReplaceSections(string id, string gameRoot, IReadOnlyCollection<string> sections)
    {
        var previous = Read(PresetPath(id));
        EnsureOwner(previous, gameRoot);
        var next = CaptureSections(previous.Name, gameRoot, sections, previous.ConsoleCommands, previous.SessionConsoleCommands);
        // Curated shared presets remain intact; editing makes a profile-owned copy.
        if (!string.IsNullOrEmpty(previous.GameKey))
        {
            PreservePreset(previous);
            next = next with { Id = previous.Id };
        }
        WritePreset(PresetPath(next.Id), next, true);
        RememberActive(next.Id, gameRoot);
        return Info(next);
    }

    public string ApplySections(string id, string gameRoot, IReadOnlyCollection<string> sections)
    {
        var data = Read(PresetPath(id));
        EnsureOwner(data, gameRoot);
        var chosen = NormalizeSections(sections);
        if (data.Schema == 2 && chosen.Except(data.Sections!, StringComparer.Ordinal).Any())
            throw new InvalidOperationException("Выбранных разделов нет в этом пресете. Сохраните их в новый набор или перезапишите текущий.");
        if (data.Schema == 1)
        {
            // Match legacy values against this installation's actual schema. Never copy
            // whole files, install absent addon settings, or import local hardware values.
            var files = Targets(gameRoot);
            var current = ConfigurationPresetSections.Read(ReadBytes(files.UserSource!, MaximumFileBytes),
                ReadBytes(files.AxrSource!, MaximumFileBytes), AnomalyConfigurationManager.Load(gameRoot, _mo2Root, _profile));
            var savedUser = CompatiblePresetSettings.ReadValues(data.UserLtx, true);
            var savedAxr = CompatiblePresetSettings.ReadValues(data.AxrOptions, false);
            var values = current.Where(v => chosen.Contains(v.SectionId))
                .Where(v => (v.UserLtx ? savedUser : savedAxr).ContainsKey(v.Key))
                .Select(v => v with { Value = (v.UserLtx ? savedUser : savedAxr)[v.Key] }).ToArray();
            data = ValuesPreset(data.Name, gameRoot, chosen, values, data.ConsoleCommands, data.SessionConsoleCommands);
            WritePreset(PresetPath(data.Id), data, false);
        }
        else if (!chosen.SequenceEqual(data.Sections!))
        {
            data = ValuesPreset(data.Name, gameRoot, chosen,
                data.Values!.Where(v => chosen.Contains(v.SectionId)).ToArray(), data.ConsoleCommands, data.SessionConsoleCommands);
            WritePreset(PresetPath(data.Id), data, false);
        }
        return ApplyData(data, gameRoot, activateId: data.Id);
    }

    private void EnsureOwner(Preset data, string gameRoot)
    {
        if (!string.IsNullOrEmpty(data.GameKey) && data.GameKey != GameKey(gameRoot))
            throw new InvalidOperationException("Этот личный пресет относится к другой игре или профилю MO2.");
    }

    private Preset CaptureSections(string name, string gameRoot, IReadOnlyCollection<string> sections,
        string? commands = null, string? sessionCommands = null)
    {
        var chosen = NormalizeSections(sections);
        var files = Targets(gameRoot);
        var values = ConfigurationPresetSections.Read(ReadBytes(files.UserSource!, MaximumFileBytes),
            ReadBytes(files.AxrSource!, MaximumFileBytes), AnomalyConfigurationManager.Load(gameRoot, _mo2Root, _profile))
            .Where(v => chosen.Contains(v.SectionId)).ToArray();
        return ValuesPreset(name, gameRoot, chosen, values, commands, sessionCommands);
    }

    private Preset ValuesPreset(string name, string gameRoot, string[] sections, ConfigurationPresetValue[] values,
        string? commands, string? sessionCommands)
    {
        if (values.Length == 0 && !sections.Contains(ConfigurationPresetSections.Commands))
            throw new InvalidOperationException("В выбранных разделах нет сохранённых параметров. Сначала сохраните настройки в игре.");
        var includeCommands = sections.Contains(ConfigurationPresetSections.Commands);
        var data = new Preset(2, Guid.NewGuid().ToString("N"), name, DateTimeOffset.UtcNow,
            [], [], Hash([]), Hash([]), GameKey(gameRoot),
            includeCommands ? GameStartupCommands.Normalize(commands ?? string.Empty) : null,
            includeCommands ? GameStartupCommands.Normalize(sessionCommands ?? string.Empty) : null,
            Sections: sections, Values: values);
        Validate(data);
        return data;
    }

    private static string[] NormalizeSections(IEnumerable<string> sections)
    {
        var result = sections.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (result.Length == 0 || result.Length > 1024 || result.Any(s => string.IsNullOrWhiteSpace(s)
            || s.Length > 512 || s.Any(char.IsControl) || s != ConfigurationPresetSections.Commands
                && !s.StartsWith("anomaly/", StringComparison.Ordinal) && !s.StartsWith("mcm/", StringComparison.Ordinal)))
            throw new ArgumentException("Выберите хотя бы один раздел настроек.");
        return result;
    }

    /// <summary>
    /// Installs the curated snapshots shipped inside the signed launcher, not live game settings.
    /// Never activates a preset or overwrites a player's copy. Import receipts also preserve deletions.
    /// </summary>
    public int ImportBundledPresets()
    {
        const string prefix = "Anthology.ConfigurationPresets.";
        var assembly = typeof(GameConfigurationPresetStore).Assembly;
        // Validate the entire bundle before writing any player files.
        var presets = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                if (stream.Length <= 0 || stream.Length > 24 * 1024 * 1024)
                    throw new InvalidDataException("Недопустимый размер встроенного пресета.");
                var data = JsonSerializer.Deserialize<Preset>(stream, Json)
                           ?? throw new InvalidDataException("Встроенный пресет пуст.");
                Validate(data);
                ValidateName(data.Name);
                if (name != prefix + data.Id + ".json" || !string.IsNullOrEmpty(data.GameKey)
                    || data.UserTargetExisted is not null || data.AxrTargetExisted is not null || data.PreviousSelectedId is not null)
                    throw new InvalidDataException("Встроенный пресет содержит данные локальной установки.");
                return data;
            }).ToArray();
        var imported = 0;
        foreach (var data in presets)
        {
            var receipt = Path.Combine(_root, "BundledImports", data.Id + ".json");
            SafePath(receipt);
            if (File.Exists(receipt)) continue;
            var destination = PresetPath(data.Id);
            if (!File.Exists(destination))
            {
                try { WritePreset(destination, data, overwrite: false); imported++; }
                catch (IOException) when (File.Exists(destination))
                {
                    // Another launcher may have installed/edited it in the meantime; keep its copy.
                }
            }
            WriteBytes(receipt, JsonSerializer.SerializeToUtf8Bytes(new
            {
                data.Id, data.UserSha256, data.AxrSha256,
            }, Json), overwrite: true);
        }
        return imported;
    }

    public GameConfigurationPresetInfo Create(string name, string gameRoot, string? consoleCommands = null, string? sessionConsoleCommands = null)
    {
        ValidateName(name);
        var data = Capture(name.Trim(), gameRoot);
        if (consoleCommands is not null) data = data with { ConsoleCommands = GameStartupCommands.Normalize(consoleCommands) };
        if (sessionConsoleCommands is not null) data = data with { SessionConsoleCommands = GameStartupCommands.Normalize(sessionConsoleCommands) };
        WritePreset(PresetPath(data.Id), data, overwrite: false);
        RememberActive(data.Id, gameRoot);
        return Info(data);
    }

    public GameConfigurationPresetInfo Replace(string id, string gameRoot)
    {
        var path = PresetPath(id);
        var previous = Read(path);
        var next = Capture(previous.Name, gameRoot) with
        { Id = previous.Id, ConsoleCommands = previous.ConsoleCommands, SessionConsoleCommands = previous.SessionConsoleCommands };
        PreservePreset(previous);
        WritePreset(path, next, overwrite: true);
        return Info(next);
    }

    public GameConfigurationPresetInfo Rename(string id, string name)
    {
        ValidateName(name);
        var path = PresetPath(id);
        var data = Read(path) with { Name = name.Trim(), UpdatedAt = DateTimeOffset.UtcNow };
        WritePreset(path, data, overwrite: true);
        return Info(data);
    }

    public string Delete(string id)
    {
        var path = PresetPath(id);
        var data = Read(path);
        var trash = PreservePreset(data);
        File.Delete(path); // the validated exact snapshot remains in Trash
        return trash;
    }

    public string Apply(string id, string gameRoot)
    {
        return ApplyData(Read(PresetPath(id)), gameRoot, activateId: id);
    }

    public string ApplyCompatible(string id, string gameRoot) =>
        ApplyData(Read(PresetPath(id)), gameRoot, activateId: id, compatible: true);

    private string SelectedPath(string gameRoot) => Path.Combine(_root, "Selected", GameKey(gameRoot) + ".json");

    private void RememberActive(string id, string gameRoot) =>
        WriteBytes(SelectedPath(gameRoot), JsonSerializer.SerializeToUtf8Bytes(id), true);

    public string? SelectedId(string gameRoot)
    {
        var path = SelectedPath(gameRoot);
        SafePath(path);
        if (!File.Exists(path)) return null;
        var id = JsonSerializer.Deserialize<string>(ReadBytes(path, 1024));
        return Guid.TryParseExact(id, "N", out _) && File.Exists(PresetPath(id!)) ? id : null;
    }

    /// <summary>Called after the game exits, never while it may still write its configuration.</summary>
    public bool CaptureGameChanges(string gameRoot, bool scopedOnly = false)
    {
        var id = SelectedId(gameRoot);
        if (id is null) return false;
        var previous = Read(PresetPath(id));
        // Old active snapshots must be explicitly converted by selecting sections.
        if (scopedOnly && previous.Schema != 2) return false;
        if (previous.Schema == 2)
        {
            EnsureOwner(previous, gameRoot);
            var captured = CaptureSections(previous.Name, gameRoot, previous.Sections!, previous.ConsoleCommands, previous.SessionConsoleCommands);
            if (JsonSerializer.Serialize(previous.Values, Json) == JsonSerializer.Serialize(captured.Values, Json)) return false;
            PreservePreset(previous);
            WritePreset(PresetPath(id), captured with { Id = id }, true);
            return true;
        }
        var next = Capture(previous.Name, gameRoot);
        if (previous.UserSha256 == next.UserSha256 && previous.AxrSha256 == next.AxrSha256) return false;
        Replace(id, gameRoot);
        return true;
    }

    public void SaveCommands(string id, string commands, string? sessionCommands = null)
    {
        var normalized = GameStartupCommands.Normalize(commands);
        var path = PresetPath(id);
        var previous = Read(path);
        if (previous.Schema == 2 && !previous.Sections!.Contains(ConfigurationPresetSections.Commands))
            throw new InvalidOperationException("Автокоманды не включены в состав этого пресета.");
        var session = GameStartupCommands.Normalize(sessionCommands ?? previous.SessionConsoleCommands ?? string.Empty);
        PreservePreset(previous);
        WritePreset(path, previous with { ConsoleCommands = normalized, SessionConsoleCommands = session, UpdatedAt = DateTimeOffset.UtcNow }, true);
    }

    public string ActiveCommands(string gameRoot) => ReadActiveCommands(ActivePath(gameRoot));
    public string ActiveSessionCommands(string gameRoot) => ReadActiveCommands(ActiveSessionPath(gameRoot));

    private static string ReadActiveCommands(string path)
    {
        SafePath(path);
        if (!File.Exists(path)) return string.Empty;
        return GameStartupCommands.Normalize(JsonSerializer.Deserialize<string>(ReadBytes(path, 1024 * 1024)) ?? string.Empty);
    }

    public void PrepareLaunch(string gameRoot)
    {
        var files = GameConfigurationFiles.Resolve(gameRoot, _mo2Root, _profile);
        var createdUser = files.UserTarget is not null && !File.Exists(files.UserTarget) && files.UserSource is not null;
        if (createdUser) WriteBytes(files.UserTarget!, ReadBytes(files.UserSource!, MaximumFileBytes), false);
        try
        {
            GameSessionCommands.Prepare(gameRoot, ActiveSessionCommands(gameRoot),
                () => GameStartupCommands.Prepare(gameRoot, ActiveCommands(gameRoot),
                    Path.Combine(_root, "StartupBackups", GameKey(gameRoot), "user.ltx"), files.UserTarget),
                files.UserTarget, _mo2Root is null ? null : Path.Combine(
                    GameConfigurationFiles.ResolveDirectory(_mo2Root, "overwrite_directory", "overwrite"), "gamedata", "scripts"));
        }
        catch
        {
            if (createdUser) File.Delete(files.UserTarget!);
            throw;
        }
    }

    private string ActivePath(string gameRoot) => Path.Combine(_root, "Active", GameKey(gameRoot) + ".json");
    private string ActiveSessionPath(string gameRoot) => Path.Combine(_root, "ActiveSession", GameKey(gameRoot) + ".json");

    public bool HasBackup(string gameRoot) => LatestBackup(gameRoot) is not null;

    public string RestoreBackup(string gameRoot)
    {
        var path = LatestBackup(gameRoot) ?? throw new FileNotFoundException("Резервная копия настроек не найдена.");
        var data = Read(path);
        if (data.GameKey != GameKey(gameRoot)) throw new InvalidDataException("Резервная копия относится к другой установке игры.");
        return ApplyData(data, gameRoot, restoringBackup: true, activateId: data.PreviousSelectedId);
    }

    private string ApplyData(Preset data, string gameRoot, bool restoringBackup = false, string? activateId = null,
        bool compatible = false)
    {
        Validate(data);
        if (data.Schema == 2) EnsureOwner(data, gameRoot);
        var files = Targets(gameRoot);
        var user = files.UserTarget!;
        var axr = files.AxrTarget!;
        var before = Capture("Перед применением: " + data.Name, gameRoot) with
        {
            UserTargetExisted = File.Exists(user), AxrTargetExisted = File.Exists(axr),
            PreviousSelectedId = SelectedId(gameRoot),
        };
        if (data.Schema == 2)
        {
            var exactUser = ReadBytes(files.UserSource!, MaximumFileBytes);
            before = before with { UserLtx = exactUser, UserSha256 = Hash(exactUser) };
        }
        var backup = Path.Combine(_root, "Backups", GameKey(gameRoot), before.Id + ".json");
        WritePreset(backup, before, overwrite: false);
        var changed = new List<(string Path, byte[]? Original)>();
        var userPayload = compatible ? CompatiblePresetSettings.Merge(before.UserLtx, data.UserLtx, true) : data.UserLtx;
        var axrPayload = compatible ? CompatiblePresetSettings.Merge(before.AxrOptions, data.AxrOptions, false) : data.AxrOptions;
        if (data.Schema == 2)
        {
            // The current installation decides which keys belong to each section.
            // A stale (or edited) preset must never reach into another section.
            var currentKeys = ConfigurationPresetSections.Read(before.UserLtx, before.AxrOptions,
                    AnomalyConfigurationManager.Load(gameRoot, _mo2Root, _profile))
                .Select(v => (v.SectionId, v.UserLtx, Key: v.Key.ToUpperInvariant())).ToHashSet();
            var applicable = data.Values!.Where(v => currentKeys.Contains((v.SectionId, v.UserLtx, v.Key.ToUpperInvariant()))).ToArray();
            userPayload = CompatiblePresetSettings.MergeValues(before.UserLtx,
                applicable.Where(v => v.UserLtx).ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase), true);
            axrPayload = CompatiblePresetSettings.MergeValues(before.AxrOptions,
                applicable.Where(v => !v.UserLtx).ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase), false);
        }
        try
        {
            if (data.Schema != 2 || !userPayload.AsSpan().SequenceEqual(before.UserLtx))
                Change(user, restoringBackup && data.UserTargetExisted == false ? null : userPayload);
            if (data.Schema != 2 || !axrPayload.AsSpan().SequenceEqual(before.AxrOptions))
                Change(axr, restoringBackup && data.AxrTargetExisted == false ? null : axrPayload);
            if (data.Schema != 2 || data.Sections!.Contains(ConfigurationPresetSections.Commands))
            {
                Change(ActivePath(gameRoot), JsonSerializer.SerializeToUtf8Bytes(data.ConsoleCommands ?? string.Empty));
                Change(ActiveSessionPath(gameRoot), JsonSerializer.SerializeToUtf8Bytes(data.SessionConsoleCommands ?? string.Empty));
            }
            Change(SelectedPath(gameRoot), activateId is null ? null : JsonSerializer.SerializeToUtf8Bytes(activateId));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            var errors = new List<Exception> { failure };
            foreach (var item in changed.AsEnumerable().Reverse())
            {
                try { if (item.Original is null) File.Delete(item.Path); else WriteBytes(item.Path, item.Original, true); }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException) { errors.Add(rollback); }
            }
            if (errors.Count > 1)
                throw new IOException($"Не удалось полностью вернуть настройки. Резервная копия: {backup}", new AggregateException(errors));
            throw new IOException($"Пресет не применён; изменения отменены. Резервная копия: {backup}", failure);

        }
        return backup;

        void Change(string path, byte[]? bytes)
        {
            SafePath(path);
            var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (bytes is null) File.Delete(path); else WriteBytes(path, bytes, true);
            changed.Add((path, original));
            if (bytes is not null && !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new IOException("Проверка записанных настроек не пройдена.");
        }
    }

    private Preset Capture(string name, string gameRoot)
    {
        var files = Targets(gameRoot);
        var userBytes = GameStartupCommands.WithoutHook(ReadBytes(files.UserSource!, MaximumFileBytes));
        var axrBytes = ReadBytes(files.AxrSource!, MaximumFileBytes);
        return new(1, Guid.NewGuid().ToString("N"), name, DateTimeOffset.UtcNow,
            userBytes, axrBytes, Hash(userBytes), Hash(axrBytes), GameKey(gameRoot), ActiveCommands(gameRoot), ActiveSessionCommands(gameRoot));
    }

    private GameConfigurationFiles Targets(string gameRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        var root = Path.GetFullPath(gameRoot);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Папка игры не найдена.");
        var files = GameConfigurationFiles.Resolve(root, _mo2Root, _profile);
        if (files.UserSource is null) throw new FileNotFoundException("user.ltx не найден. Запустите игру и сохраните настройки.");
        if (files.AxrSource is null) throw new FileNotFoundException("axr_options.ltx не найден в игре, активных модах и overwrite. Запустите игру и сохраните настройки.");
        SafePath(files.UserSource); SafePath(files.UserTarget!); SafePath(files.AxrSource); SafePath(files.AxrTarget!);
        return files;
    }

    private string? LatestBackup(string gameRoot)
    {
        var directory = Path.Combine(_root, "Backups", GameKey(gameRoot));
        SafePath(directory);
        return !Directory.Exists(directory) ? null : Directory.EnumerateFiles(directory, "*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private string PreservePreset(Preset data)
    {
        var target = Path.Combine(_root, "Trash", Guid.NewGuid().ToString("N") + ".json");
        WritePreset(target, data, overwrite: false);
        return target;
    }

    private string PresetPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Недопустимый идентификатор пресета.", nameof(id));
        var path = Path.Combine(_root, id + ".json");
        SafePath(path);
        return path;
    }

    private static Preset Read(string path)
    {
        var data = JsonSerializer.Deserialize<Preset>(ReadBytes(path, 24 * 1024 * 1024), Json)
            ?? throw new InvalidDataException("Пресет пуст.");
        Validate(data);
        return data;
    }

    private static void Validate(Preset data)
    {
        GameStartupCommands.Normalize(data.ConsoleCommands ?? string.Empty);
        GameStartupCommands.Normalize(data.SessionConsoleCommands ?? string.Empty);
        if (data.Schema == 2)
        {
            if (!Guid.TryParseExact(data.Id, "N", out _) || string.IsNullOrEmpty(data.GameKey)
                || data.UserLtx is not { Length: 0 } || data.AxrOptions is not { Length: 0 } || data.Sections is null || data.Values is null
                || data.Values.Length > 20000 || data.Values.Any(v => v is null || !data.Sections.Contains(v.SectionId)
                    || string.IsNullOrWhiteSpace(v.Key) || v.Key.Length > 1024 || v.Key.IndexOfAny(['\r', '\n']) >= 0
                    || v.UserLtx && v.Key.Contains('\0') || !v.UserLtx && v.Key.Count(c => c == '\0') != 1
                    || v.Value is null || v.Value.Length > 4096 || v.Value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                || data.Values.Select(v => (v.UserLtx, v.Key.ToUpperInvariant())).Distinct().Count() != data.Values.Length)
                throw new InvalidDataException("Пресет разделов повреждён.");
            _ = NormalizeSections(data.Sections);
            return;
        }
        if (data.Schema != 1 || !Guid.TryParseExact(data.Id, "N", out _)
            || data.UserLtx is not { Length: > 0 and <= MaximumFileBytes }
            || data.AxrOptions is not { Length: > 0 and <= MaximumFileBytes }
            || Hash(data.UserLtx) != data.UserSha256 || Hash(data.AxrOptions) != data.AxrSha256)
            throw new InvalidDataException("Пресет повреждён или имеет неподдерживаемый формат.");
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 || name.Any(char.IsControl))
            throw new ArgumentException("Введите название пресета (от 1 до 80 символов).", nameof(name));
    }

    private static byte[] ReadBytes(string path, int limit)
    {
        SafePath(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > limit) throw new InvalidDataException("Недопустимый размер файла настроек/пресета.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static void WritePreset(string path, Preset data, bool overwrite) =>
        WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(data, Json), overwrite);

    internal static void WriteBytes(string path, byte[] bytes, bool overwrite)
    {
        SafePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void SafePath(string path)
    {
        // Do not let a replaced snapshot/config directory redirect writes.
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current))
                && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Ссылки и точки перенаправления в пути пресета не поддерживаются.");
    }

    private string GameKey(string gameRoot) => Hash(Encoding.UTF8.GetBytes(
        (Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot))
         + (_mo2Root is null ? "" : "|MO2|" + Path.TrimEndingDirectorySeparator(_mo2Root) + "|" + _profile)).ToUpperInvariant()));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static GameConfigurationPresetInfo Info(Preset data) => new(data.Id, data.Name, data.UpdatedAt,
        data.Schema == 2 ? data.Values!.Sum(v => (long)Encoding.UTF8.GetByteCount(v.Key + v.Value))
            : data.UserLtx.LongLength + data.AxrOptions.LongLength,
        data.ConsoleCommands ?? string.Empty, data.SessionConsoleCommands ?? string.Empty, data.Sections);
    private sealed record Preset(int Schema, string Id, string Name, DateTimeOffset UpdatedAt,
        byte[] UserLtx, byte[] AxrOptions, string UserSha256, string AxrSha256, string GameKey,
        string? ConsoleCommands = null, string? SessionConsoleCommands = null,
        bool? UserTargetExisted = null, bool? AxrTargetExisted = null, string? PreviousSelectedId = null,
        string[]? Sections = null, ConfigurationPresetValue[]? Values = null);
}
