using System.Globalization;
using System.Text;

namespace Anthology.Mo2.Core;

public sealed record Mo2ExecutableDefinition(
    string Title,
    string Binary,
    string Arguments,
    string WorkingDirectory);

public sealed record Mo2InstanceSnapshot(
    bool Available,
    string Root,
    string? SelectedProfile,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<Mo2ExecutableDefinition> Executables,
    string StatusText,
    string? GamePath = null);

public sealed record Mo2ModEntry(
    string Name,
    bool Enabled,
    bool IsSeparator,
    bool IsUnmanaged,
    int Order,
    string DirectoryPath)
{
    private const string SeparatorSuffix = "_separator";

    public string DisplayName => IsSeparator && Name.EndsWith(SeparatorSuffix, StringComparison.OrdinalIgnoreCase)
        ? Name[..^SeparatorSuffix.Length]
        : Name;
}

public sealed record Mo2ProfileSnapshot(
    string Name,
    string ModListPath,
    IReadOnlyList<Mo2ModEntry> Mods);

public sealed record Mo2ProfileReconcileResult(
    Mo2ProfileSnapshot Profile,
    IReadOnlyList<string> RemovedMissingMods,
    IReadOnlyList<string> AddedDisabledMods,
    string? RecoveryPath)
{
    public bool Changed => RemovedMissingMods.Count > 0 || AddedDisabledMods.Count > 0;
}

public static class Mo2ProfileManager
{
    public const string RuntimeExecutableTitle = "__ANTHOLOGY_RUNTIME__";
    private const string OrganizerExecutable = "ModOrganizer.exe";
    private const string OrganizerConfiguration = "ModOrganizer.ini";
    private const string PortableInstanceLock = "portable.txt";
    private const string ModListFile = "modlist.txt";
    private static readonly (string FileName, string Title)[] AnomalyExecutables =
    [
        ("AnomalyDX11AVX.exe", "Anomaly (DX11-AVX)"),
        ("AnomalyDX11.exe", "Anomaly (DX11)"),
        ("AnomalyDX10AVX.exe", "Anomaly (DX10-AVX)"),
        ("AnomalyDX10.exe", "Anomaly (DX10)"),
        ("AnomalyDX9AVX.exe", "Anomaly (DX9-AVX)"),
        ("AnomalyDX9.exe", "Anomaly (DX9)"),
        ("AnomalyDX8AVX.exe", "Anomaly (DX8-AVX)"),
        ("AnomalyDX8.exe", "Anomaly (DX8)"),
    ];

    public static Mo2InstanceSnapshot Detect(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return new Mo2InstanceSnapshot(false, string.Empty, null, [], [], "Папка MO2 не выбрана");
        }

        var fullRoot = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(fullRoot, OrganizerExecutable)))
        {
            return new Mo2InstanceSnapshot(false, fullRoot, null, [], [], "ModOrganizer.exe не найден");
        }

        var profilesRoot = Path.Combine(fullRoot, "profiles");
        var profiles = Directory.Exists(profilesRoot)
            ? Directory.GetDirectories(profilesRoot)
                .Where(path => File.Exists(Path.Combine(path, ModListFile)))
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];

        var iniPath = Path.Combine(fullRoot, OrganizerConfiguration);
        var lines = File.Exists(iniPath) ? File.ReadAllLines(iniPath) : [];
        var selectedProfile = ReadSelectedProfile(lines);
        if (!profiles.Contains(selectedProfile, StringComparer.OrdinalIgnoreCase))
        {
            selectedProfile = profiles.FirstOrDefault();
        }

        var executables = ReadExecutables(lines);
        var gamePath = ReadGeneralValue(lines, "gamePath");
        var status = profiles.Length == 0
            ? "MO2 найден, но профили с modlist.txt отсутствуют"
            : executables.Length == 0
                ? "Профили найдены, но исполняемые файлы MO2 не настроены"
                : $"Профилей: {profiles.Length} · запусков: {executables.Length}";
        return new Mo2InstanceSnapshot(true, fullRoot, selectedProfile, profiles, executables, status, gamePath);
    }

    /// <summary>
    /// Makes a distributed MO2 directory a self-contained portable instance.
    /// The releaser deliberately does not manage ModOrganizer.ini because it is
    /// machine-local state. On a fresh PC the launcher therefore has to create
    /// it once before starting MO2, otherwise the instance/game wizard appears.
    /// portable.txt is also required because MO2 2.5.0 otherwise reuses the last
    /// global instance from AppData even when a valid local INI is present.
    /// </summary>
    /// <returns>True when a missing or incomplete configuration was rebuilt.</returns>
    public static bool EnsurePortableConfiguration(
        string root,
        string gameRoot,
        string? preferredProfile = null)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullGameRoot = Path.GetFullPath(gameRoot);
        var organizer = Path.Combine(fullRoot, OrganizerExecutable);
        var gameBin = Path.Combine(fullGameRoot, "bin");
        if (!File.Exists(organizer))
        {
            throw new FileNotFoundException("ModOrganizer.exe не найден.", organizer);
        }
        if (!Directory.Exists(gameBin))
        {
            throw new DirectoryNotFoundException($"Корень Anomaly не найден: {fullGameRoot}");
        }

        var profilesRoot = Path.Combine(fullRoot, "profiles");
        var profiles = Directory.Exists(profilesRoot)
            ? Directory.GetDirectories(profilesRoot)
                .Where(path => File.Exists(Path.Combine(path, ModListFile)))
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];
        if (profiles.Length == 0)
        {
            throw new DirectoryNotFoundException($"В portable-сборке MO2 не найден профиль с {ModListFile}: {profilesRoot}");
        }

        var selectedProfile = profiles.FirstOrDefault(profile =>
                                  string.Equals(profile, preferredProfile, StringComparison.OrdinalIgnoreCase))
                              ?? profiles[0];
        var iniPath = Path.Combine(fullRoot, OrganizerConfiguration);
        var rebuild = !File.Exists(iniPath);
        if (!rebuild)
        {
            var current = Detect(fullRoot);
            rebuild = current.Executables.Count == 0
                      || string.IsNullOrWhiteSpace(current.GamePath)
                      || !File.ReadLines(iniPath).Any(line =>
                          line.Equals("gameName=STALKER Anomaly", StringComparison.OrdinalIgnoreCase));
        }

        if (rebuild)
        {
            var executables = AnomalyExecutables
                .Where(item => File.Exists(Path.Combine(gameBin, item.FileName)))
                .ToArray();
            if (executables.Length == 0)
            {
                throw new FileNotFoundException("В папке bin не найдены исполняемые файлы Anomaly.", gameBin);
            }

            var lines = new List<string>
            {
                "[General]",
                "gameName=STALKER Anomaly",
                $"gamePath={EncodeQtByteArray(Mo2RuntimePaths.ToGamePath(fullGameRoot))}",
                $"selected_profile={EncodeQtByteArray(selectedProfile)}",
                "first_start=false",
                string.Empty,
                "[customExecutables]",
                $"size={executables.Length}",
            };
            for (var index = 0; index < executables.Length; index++)
            {
                var number = index + 1;
                var executable = executables[index];
                lines.Add($"{number}\\arguments=");
                lines.Add($"{number}\\binary={ToIniPath(Path.Combine(gameBin, executable.FileName))}");
                lines.Add($"{number}\\hide=false");
                lines.Add($"{number}\\ownicon=true");
                lines.Add($"{number}\\steamAppID=");
                lines.Add($"{number}\\title={executable.Title}");
                lines.Add($"{number}\\toolbar=false");
                lines.Add($"{number}\\workingDirectory={ToIniPath(gameBin)}");
            }

            if (File.Exists(iniPath))
            {
                File.Copy(iniPath, iniPath + ".anthology-backup", true);
            }
            WriteNewAtomic(iniPath, lines);
            EnsurePortableInstanceLock(fullRoot);
            return true;
        }

        RebaseGamePaths(fullRoot, fullGameRoot);
        SetSelectedProfile(fullRoot, selectedProfile);
        EnsurePortableInstanceLock(fullRoot);
        return false;
    }

    public static Mo2ProfileSnapshot ReadProfile(string root, string profileName)
    {
        var profileRoot = ResolveProfileRoot(root, profileName);
        var modListPath = Path.Combine(profileRoot, ModListFile);
        var parsed = new List<(string Name, bool Enabled, bool Unmanaged)>();
        foreach (var line in File.ReadAllLines(modListPath))
        {
            if (!TryParseModLine(line, out var name, out var enabled, out var unmanaged))
            {
                continue;
            }

            parsed.Add((name, enabled, unmanaged));
        }

        // MO2 writes modlist.txt from highest to lowest priority, while its left pane
        // displays priorities from lowest to highest. Mirror the actual MO2 view.
        var modsRoot = Path.Combine(Path.GetFullPath(root), "mods");
        var mods = parsed
            .AsEnumerable()
            .Reverse()
            .Select((item, order) => new Mo2ModEntry(
                item.Name,
                item.Enabled,
                item.Name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase),
                item.Unmanaged,
                order,
                Path.Combine(modsRoot, item.Name)))
            .ToArray();

        return new Mo2ProfileSnapshot(profileName, modListPath, mods);
    }

    public static Mo2ProfileReconcileResult ReconcileProfile(string root, string profileName)
    {
        var profileRoot = ResolveProfileRoot(root, profileName);
        var modListPath = Path.Combine(profileRoot, ModListFile);
        var modsRoot = Path.Combine(Path.GetFullPath(root), "mods");
        if (!Directory.Exists(modsRoot))
        {
            return new Mo2ProfileReconcileResult(ReadProfile(root, profileName), [], [], null);
        }

        var directoryNames = Directory.GetDirectories(modsRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(IsManagedModDirectoryName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var directorySet = new HashSet<string>(directoryNames, StringComparer.OrdinalIgnoreCase);
        var listedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removedMissing = new List<string>();
        var reconciledLines = new List<string>();

        foreach (var line in File.ReadAllLines(modListPath))
        {
            if (!TryParseModLine(line, out var name, out _, out var unmanaged))
            {
                reconciledLines.Add(line);
                continue;
            }

            if (!unmanaged && (!IsManagedModDirectoryName(name) || !directorySet.Contains(name)))
            {
                removedMissing.Add(name);
                continue;
            }

            reconciledLines.Add(line);
            if (!unmanaged)
            {
                listedDirectories.Add(name);
            }
        }

        var addedDisabled = directoryNames
            .Where(name => !listedDirectories.Contains(name))
            .ToArray();
        if (removedMissing.Count == 0 && addedDisabled.Length == 0)
        {
            return new Mo2ProfileReconcileResult(ReadProfile(root, profileName), [], [], null);
        }

        var insertIndex = reconciledLines.FindIndex(line => TryParseModLine(line, out _, out _, out _));
        if (insertIndex < 0)
        {
            insertIndex = reconciledLines.Count;
        }
        reconciledLines.InsertRange(insertIndex, addedDisabled.Select(name => $"-{name}"));

        var recoveryPath = modListPath + $".anthology-reconcile-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bak";
        File.Copy(modListPath, recoveryPath, overwrite: false);
        WriteAtomicWithBackup(modListPath, reconciledLines);
        return new Mo2ProfileReconcileResult(
            ReadProfile(root, profileName),
            removedMissing.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            addedDisabled,
            recoveryPath);
    }

    private static bool IsManagedModDirectoryName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name[0] != '.'
        && !name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase);

    public static Mo2ProfileSnapshot SetEnabled(string root, string profileName, string modName, bool enabled)
    {
        return Mutate(root, profileName, lines =>
        {
            var index = FindModLine(lines, modName);
            if (index < 0)
            {
                throw new InvalidOperationException($"Мод не найден в профиле: {modName}");
            }

            if (lines[index].StartsWith('*'))
            {
                throw new InvalidOperationException("Неуправляемый мод нельзя отключить через modlist.txt.");
            }

            lines[index] = (enabled ? "+" : "-") + lines[index][1..];
        });
    }

    public static Mo2ProfileSnapshot Move(string root, string profileName, string modName, int direction)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), "Направление должно быть -1 или 1.");
        }

        return Mutate(root, profileName, lines =>
        {
            var index = FindModLine(lines, modName);
            if (index < 0)
            {
                throw new InvalidOperationException($"Мод не найден в профиле: {modName}");
            }

            // File order is the inverse of priority order shown by MO2.
            var other = index - direction;
            while (other >= 0 && other < lines.Count && !TryParseModLine(lines[other], out _, out _, out _))
            {
                other -= direction;
            }

            if (other < 0 || other >= lines.Count)
            {
                return;
            }

            (lines[index], lines[other]) = (lines[other], lines[index]);
        });
    }

    public static Mo2ProfileSnapshot MoveTo(
        string root,
        string profileName,
        string modName,
        string targetModName)
    {
        if (string.Equals(modName, targetModName, StringComparison.Ordinal))
        {
            return ReadProfile(root, profileName);
        }

        return Mutate(root, profileName, lines =>
        {
            var parsedSlots = lines
                .Select((line, index) => new { Line = line, Index = index })
                .Where(item => TryParseModLine(item.Line, out _, out _, out _))
                .Select(item => item.Index)
                .ToArray();
            var displayLines = parsedSlots
                .Select(index => lines[index])
                .Reverse()
                .ToList();

            var sourceIndex = displayLines.FindIndex(line =>
                TryParseModLine(line, out var name, out _, out _)
                && string.Equals(name, modName, StringComparison.Ordinal));
            var targetIndex = displayLines.FindIndex(line =>
                TryParseModLine(line, out var name, out _, out _)
                && string.Equals(name, targetModName, StringComparison.Ordinal));
            if (sourceIndex < 0 || targetIndex < 0)
            {
                throw new InvalidOperationException("Перетаскиваемый мод или место назначения не найдено в профиле.");
            }

            if (modName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
            {
                if (!targetModName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Перетащите раздел на заголовок другого раздела.");
                int EndOfSection(int start)
                {
                    var end = start + 1;
                    while (end < displayLines.Count && !(TryParseModLine(displayLines[end], out var name, out _, out _)
                           && name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))) end++;
                    return end;
                }
                var end = EndOfSection(sourceIndex);
                var block = displayLines.GetRange(sourceIndex, end - sourceIndex);
                if (block.Any(line => line.StartsWith('*')))
                    throw new InvalidOperationException("Раздел содержит неуправляемый мод; перемещение заблокировано.");
                var destination = sourceIndex < targetIndex ? EndOfSection(targetIndex) - block.Count : targetIndex;
                displayLines.RemoveRange(sourceIndex, block.Count);
                displayLines.InsertRange(destination, block);
            }
            else
            {
                var sourceLine = displayLines[sourceIndex];
                if (sourceLine.StartsWith('*')) throw new InvalidOperationException("Неуправляемый мод нельзя перемещать.");
                displayLines.RemoveAt(sourceIndex);
                displayLines.Insert(Math.Clamp(targetIndex, 0, displayLines.Count), sourceLine);
            }

            var fileOrder = displayLines.AsEnumerable().Reverse().ToArray();
            for (var index = 0; index < parsedSlots.Length; index++)
            {
                lines[parsedSlots[index]] = fileOrder[index];
            }
        });
    }

    public static void SetSelectedProfile(string root, string profileName)
    {
        ResolveProfileRoot(root, profileName);
        var path = Path.Combine(Path.GetFullPath(root), OrganizerConfiguration);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("ModOrganizer.ini не найден.", path);
        }

        var lines = File.ReadAllLines(path).ToList();
        var index = lines.FindIndex(line => line.StartsWith("selected_profile=", StringComparison.OrdinalIgnoreCase));
        var value = $"selected_profile={EncodeQtByteArray(profileName)}";
        if (index >= 0 && string.Equals(lines[index], value, StringComparison.Ordinal))
        {
            return;
        }

        if (index >= 0)
        {
            lines[index] = value;
        }
        else
        {
            var general = lines.FindIndex(line => string.Equals(line.Trim(), "[General]", StringComparison.OrdinalIgnoreCase));
            lines.Insert(general >= 0 ? general + 1 : 0, value);
        }

        var backup = path + ".anthology-backup";
        File.Copy(path, backup, true);
        var temporary = path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public static void RebaseGamePaths(string root, string gameRoot)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullGameRoot = Path.GetFullPath(gameRoot);
        var gameBin = Path.Combine(fullGameRoot, "bin");
        if (!Directory.Exists(fullGameRoot) || !Directory.Exists(gameBin))
        {
            throw new DirectoryNotFoundException($"Корень Anomaly не найден: {fullGameRoot}");
        }

        var path = Path.Combine(fullRoot, OrganizerConfiguration);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("ModOrganizer.ini не найден.", path);
        }

        var lines = File.ReadAllLines(path).ToList();
        var changed = false;
        var gamePathLine = lines.FindIndex(line => line.StartsWith("gamePath=", StringComparison.OrdinalIgnoreCase));
        var encodedGamePath = $"gamePath={EncodeQtByteArray(Mo2RuntimePaths.ToGamePath(fullGameRoot))}";
        if (gamePathLine >= 0)
        {
            if (!string.Equals(lines[gamePathLine], encodedGamePath, StringComparison.Ordinal))
            {
                lines[gamePathLine] = encodedGamePath;
                changed = true;
            }
        }
        else
        {
            var general = lines.FindIndex(line => string.Equals(line.Trim(), "[General]", StringComparison.OrdinalIgnoreCase));
            lines.Insert(general >= 0 ? general + 1 : 0, encodedGamePath);
            changed = true;
        }

        var rebasedExecutables = new HashSet<int>();
        var inExecutables = false;
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex].Trim();
            if (line.StartsWith('['))
            {
                inExecutables = string.Equals(line, "[customExecutables]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inExecutables || !TryReadExecutableSetting(line, out var executableIndex, out var field, out var value)
                || !field.Equals("binary", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileName = Path.GetFileName(NormalizeIniPath(DecodeQtByteArray(value)));
            if (!fileName.StartsWith("Anomaly", StringComparison.OrdinalIgnoreCase)
                || !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.Combine(gameBin, fileName);
            if (!File.Exists(target))
            {
                continue;
            }

            rebasedExecutables.Add(executableIndex);
            var replacement = $"{executableIndex}\\binary={ToIniPath(target)}";
            if (!string.Equals(lines[lineIndex], replacement, StringComparison.Ordinal))
            {
                lines[lineIndex] = replacement;
                changed = true;
            }
        }

        inExecutables = false;
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex].Trim();
            if (line.StartsWith('['))
            {
                inExecutables = string.Equals(line, "[customExecutables]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inExecutables || !TryReadExecutableSetting(line, out var executableIndex, out var field, out _)
                || !field.Equals("workingDirectory", StringComparison.OrdinalIgnoreCase)
                || !rebasedExecutables.Contains(executableIndex))
            {
                continue;
            }

            var replacement = $"{executableIndex}\\workingDirectory={ToIniPath(gameBin)}";
            if (!string.Equals(lines[lineIndex], replacement, StringComparison.Ordinal))
            {
                lines[lineIndex] = replacement;
                changed = true;
            }
        }

        if (changed)
        {
            WriteAtomicWithBackup(path, lines);
        }
    }

    public static void AddMod(string root, string profileName, string modName, bool enabled)
    {
        var profileRoot = ResolveProfileRoot(root, profileName);
        var path = Path.Combine(profileRoot, ModListFile);
        var lines = File.ReadAllLines(path).ToList();
        if (FindModLine(lines, modName) >= 0)
        {
            return;
        }

        lines.Insert(0, (enabled ? "+" : "-") + modName);
        WriteAtomicWithBackup(path, lines);
    }

    internal static void AddOrEnableMod(string root, string profileName, string modName)
    {
        var profileRoot = ResolveProfileRoot(root, profileName);
        var path = Path.Combine(profileRoot, ModListFile);
        var lines = File.ReadAllLines(path).ToList();
        var index = FindModLine(lines, modName);
        if (index < 0)
        {
            lines.Insert(0, "+" + modName);
        }
        else
        {
            if (lines[index].StartsWith('*'))
            {
                throw new InvalidOperationException("Неуправляемый мод нельзя изменить через modlist.txt.");
            }
            if (lines[index].StartsWith('+'))
            {
                return;
            }
            lines[index] = "+" + lines[index][1..];
        }

        // One atomic profile mutation preserves the pre-install backup. Calling
        // AddMod followed by SetEnabled overwrote that recovery point.
        WriteAtomicWithBackup(path, lines);
    }

    public static void CreateProfile(string root, string profileName, string? sourceProfile)
    {
        ValidateSimpleName(profileName, "профиля");
        var fullRoot = Path.GetFullPath(root);
        var profilesRoot = Path.GetFullPath(Path.Combine(fullRoot, "profiles"));
        Directory.CreateDirectory(profilesRoot);
        var destination = Path.GetFullPath(Path.Combine(profilesRoot, profileName));
        if (!destination.StartsWith(profilesRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Путь профиля выходит за пределы MO2.");
        }
        if (Directory.Exists(destination))
        {
            throw new InvalidOperationException($"Профиль уже существует: {profileName}");
        }

        Directory.CreateDirectory(destination);
        try
        {
            if (!string.IsNullOrWhiteSpace(sourceProfile))
            {
                var source = ResolveProfileRoot(root, sourceProfile);
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
                {
                    File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
                }
            }

            var modList = Path.Combine(destination, ModListFile);
            if (!File.Exists(modList))
            {
                File.WriteAllText(modList, "# Generated by Anthology Next" + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            Directory.Delete(destination, true);
            throw;
        }
    }

    public static string AddSeparator(string root, string profileName, string displayName)
    {
        ValidateSimpleName(displayName, "разделителя");
        var folderName = displayName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase)
            ? displayName
            : displayName + "_separator";
        var modsRoot = Path.GetFullPath(Path.Combine(Path.GetFullPath(root), "mods"));
        Directory.CreateDirectory(modsRoot);
        var path = Path.GetFullPath(Path.Combine(modsRoot, folderName));
        if (!path.StartsWith(modsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Путь разделителя выходит за пределы mods.");
        }
        Directory.CreateDirectory(path);
        AddMod(root, profileName, folderName, enabled: true);
        return folderName;
    }

    private static Mo2ProfileSnapshot Mutate(string root, string profileName, Action<List<string>> mutation)
    {
        var profileRoot = ResolveProfileRoot(root, profileName);
        var path = Path.Combine(profileRoot, ModListFile);
        var lines = File.ReadAllLines(path).ToList();
        mutation(lines);

        WriteAtomicWithBackup(path, lines);

        return ReadProfile(root, profileName);
    }

    private static void WriteAtomicWithBackup(string path, IReadOnlyCollection<string> lines)
    {
        var backup = path + ".anthology-backup";
        File.Copy(path, backup, true);
        var temporary = path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static void WriteNewAtomic(string path, IReadOnlyCollection<string> lines)
    {
        var temporary = path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static void EnsurePortableInstanceLock(string root)
    {
        var path = Path.Combine(root, PortableInstanceLock);
        if (File.Exists(path))
        {
            return;
        }

        WriteNewAtomic(path, ["Anthology portable MO2 instance lock."]);
    }

    internal static string ResolveProfileRoot(string root, string profileName)
    {
        var fullRoot = Path.GetFullPath(root);
        var profilesRoot = Path.GetFullPath(Path.Combine(fullRoot, "profiles"));
        if (!Directory.Exists(profilesRoot))
        {
            throw new DirectoryNotFoundException($"Каталог профилей MO2 не найден: {profilesRoot}");
        }

        var match = Directory.GetDirectories(profilesRoot)
            .FirstOrDefault(path => string.Equals(Path.GetFileName(path), profileName, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new DirectoryNotFoundException($"Профиль MO2 не найден: {profileName}");
        }

        var fullMatch = Path.GetFullPath(match);
        if (!fullMatch.StartsWith(profilesRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Путь профиля выходит за пределы каталога MO2.");
        }

        if (!File.Exists(Path.Combine(fullMatch, ModListFile)))
        {
            throw new FileNotFoundException("В профиле отсутствует modlist.txt.", Path.Combine(fullMatch, ModListFile));
        }

        return fullMatch;
    }

    private static void ValidateSimpleName(string value, string subject)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value is "." or ".."
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.Contains(Path.DirectorySeparatorChar)
            || value.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new InvalidDataException($"Некорректное имя {subject}.");
        }
    }

    private static int FindModLine(List<string> lines, string modName)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            if (TryParseModLine(lines[index], out var currentName, out _, out _)
                && string.Equals(currentName, modName, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool TryParseModLine(string line, out string name, out bool enabled, out bool unmanaged)
    {
        name = string.Empty;
        enabled = false;
        unmanaged = false;
        if (string.IsNullOrWhiteSpace(line) || line.Length < 2 || line[0] is not ('+' or '-' or '*'))
        {
            return false;
        }

        name = line[1..];
        enabled = line[0] is '+' or '*';
        unmanaged = line[0] == '*';
        return name.Length > 0;
    }

    private static string? ReadSelectedProfile(IEnumerable<string> lines)
    {
        var value = lines.FirstOrDefault(line => line.StartsWith("selected_profile=", StringComparison.OrdinalIgnoreCase));
        if (value is null)
        {
            return null;
        }

        return DecodeQtByteArray(value[(value.IndexOf('=') + 1)..]);
    }

    private static string? ReadGeneralValue(IEnumerable<string> lines, string key)
    {
        var prefix = key + "=";
        var value = lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (value is null)
        {
            return null;
        }

        var decoded = DecodeQtByteArray(value[prefix.Length..]);
        return string.IsNullOrWhiteSpace(decoded) ? null : NormalizeIniPath(decoded);
    }

    // MO2 2.5.0 crashes in its Boost command-line parser when -a contains
    // Cyrillic (including save names). Keep the command line ASCII and let
    // QSettings read the Unicode arguments from one launcher-owned entry.
    // User executable definitions and their arguments are never overwritten.
    public static string PrepareRuntimeExecutable(string root, string sourceTitle, string arguments)
    {
        var source = Detect(root).Executables.SingleOrDefault(e => e.Title.Equals(sourceTitle, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException("Выбранный запуск отсутствует в ModOrganizer.ini");
        return PrepareRuntimeExecutable(root, source, arguments);
    }

    public static string PrepareRuntimeExecutable(string root, Mo2ExecutableDefinition source, string arguments)
    {
        if (arguments.Any(char.IsControl)) throw new ArgumentException("Invalid game arguments.", nameof(arguments));
        var path = Path.Combine(Path.GetFullPath(root), OrganizerConfiguration);
        var lines = File.ReadAllLines(path).ToList();
        var begin = lines.FindIndex(l => l.Trim().Equals("[customExecutables]", StringComparison.OrdinalIgnoreCase));
        if (begin < 0) throw new InvalidDataException("В ModOrganizer.ini отсутствует customExecutables.");
        var end = lines.FindIndex(begin + 1, l => l.TrimStart().StartsWith('['));
        if (end < 0) end = lines.Count;
        var entries = new Dictionary<int, Dictionary<string, string>>();
        for (var i = begin + 1; i < end; i++)
            if (TryReadExecutableSetting(lines[i].Trim(), out var number, out var field, out var value))
            {
                if (!entries.TryGetValue(number, out var entry)) entries[number] = entry = new(StringComparer.OrdinalIgnoreCase);
                entry[field] = value;
            }
        var existing = entries.FirstOrDefault(p => DecodeQtByteArray(p.Value.GetValueOrDefault("title") ?? "") == RuntimeExecutableTitle);
        if (existing.Value is not null && !HasRuntimeExecutableMarker(lines))
            throw new InvalidDataException("Имя служебного запуска Anthology уже занято пользовательской записью.");
        var index = existing.Value is null ? entries.Keys.DefaultIfEmpty(0).Max() + 1 : existing.Key;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = RuntimeExecutableTitle,
            ["binary"] = EncodeQtByteArray(ToIniPath(source.Binary)),
            ["workingDirectory"] = EncodeQtByteArray(ToIniPath(source.WorkingDirectory)),
            ["arguments"] = EncodeQtByteArray(arguments), ["hide"] = "true",
        };
        for (var i = end - 1; i > begin; i--)
            if (lines[i].TrimStart().StartsWith("size=", StringComparison.OrdinalIgnoreCase)
                || TryReadExecutableSetting(lines[i].Trim(), out var number, out _, out _) && number == index)
            { lines.RemoveAt(i); end--; }
        lines.InsertRange(end, fields.Select(p => $"{index}\\{p.Key}={p.Value}").Append($"size={Math.Max(index, entries.Keys.DefaultIfEmpty(0).Max())}"));
        if (!HasRuntimeExecutableMarker(lines))
        {
            // MO2 rewrites the executable maps, dropping unknown map fields.
            // Keep ownership outside that array so a normal MO2 exit preserves it.
            lines.Add("[AnthologyLauncherRuntime]");
            lines.Add("executable=" + RuntimeExecutableTitle);
        }
        WriteAtomicWithBackup(path, lines);
        return RuntimeExecutableTitle;
    }

    private static bool HasRuntimeExecutableMarker(IEnumerable<string> lines)
    {
        var inside = false;
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (line.StartsWith('[')) inside = line.Equals("[AnthologyLauncherRuntime]", StringComparison.OrdinalIgnoreCase);
            else if (inside && line == "executable=" + RuntimeExecutableTitle) return true;
        }
        return false;
    }

    private static Mo2ExecutableDefinition[] ReadExecutables(IEnumerable<string> lines)
    {
        var runtimeOwned = HasRuntimeExecutableMarker(lines);
        var inSection = false;
        var values = new Dictionary<int, Dictionary<string, string>>();
        foreach (var sourceLine in lines)
        {
            var line = sourceLine.Trim();
            if (line.StartsWith('['))
            {
                inSection = string.Equals(line, "[customExecutables]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
            {
                continue;
            }

            var equals = line.IndexOf('=');
            var slash = IndexOfIniPathSeparator(line);
            if (slash <= 0 || equals <= slash
                || !int.TryParse(line[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                continue;
            }

            if (!values.TryGetValue(index, out var executable))
            {
                executable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                values[index] = executable;
            }

            executable[line[(slash + 1)..equals]] = line[(equals + 1)..];
        }

        return values.OrderBy(pair => pair.Key)
            .Select(pair => pair.Value)
            .Where(value => !(runtimeOwned
                             && DecodeQtByteArray(value.GetValueOrDefault("title") ?? "") == RuntimeExecutableTitle))
            .Where(value => value.TryGetValue("title", out var title)
                            && !string.IsNullOrWhiteSpace(DecodeQtByteArray(title)))
            .Select(value => new Mo2ExecutableDefinition(
                DecodeQtByteArray(value["title"]),
                NormalizeIniPath(DecodeQtByteArray(value.GetValueOrDefault("binary") ?? string.Empty)),
                DecodeQtByteArray(value.GetValueOrDefault("arguments") ?? string.Empty),
                NormalizeIniPath(DecodeQtByteArray(value.GetValueOrDefault("workingDirectory") ?? string.Empty))))
            .ToArray();
    }

    private static bool TryReadExecutableSetting(
        string line,
        out int executableIndex,
        out string field,
        out string value)
    {
        executableIndex = 0;
        field = string.Empty;
        value = string.Empty;
        var slash = IndexOfIniPathSeparator(line);
        var equals = line.IndexOf('=');
        if (slash <= 0 || equals <= slash
            || !int.TryParse(line[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out executableIndex))
        {
            return false;
        }

        field = line[(slash + 1)..equals];
        value = line[(equals + 1)..];
        return true;
    }

    private static int IndexOfIniPathSeparator(string value)
    {
        var backslash = value.IndexOf('\\');
        var slash = value.IndexOf('/');
        return backslash < 0
            ? slash
            : slash < 0
                ? backslash
                : Math.Min(backslash, slash);
    }

    private static string NormalizeIniPath(string? value) =>
        Mo2RuntimePaths.ToNativePath(value ?? string.Empty);

    private static string ToIniPath(string value) =>
        Mo2RuntimePaths.ToGamePath(value).Replace('\\', '/');

    internal static string DecodeQtByteArray(string value)
    {
        const string prefix = "@ByteArray(";
        var serialized = value.Trim();
        if (serialized.Length >= 2 && serialized[0] == '"' && serialized[^1] == '"')
        {
            serialized = serialized[1..^1];
        }

        if (!serialized.StartsWith(prefix, StringComparison.Ordinal) || !serialized.EndsWith(')'))
        {
            return value;
        }

        var bytes = new List<byte>();
        var content = serialized[prefix.Length..^1];
        for (var index = 0; index < content.Length; index++)
        {
            if (content[index] != '\\' || index + 1 >= content.Length)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(content[index].ToString()));
                continue;
            }

            var escaped = content[index + 1];
            if (escaped == 'x')
            {
                var hexStart = index + 2;
                var hexLength = 0;
                while (hexLength < 2
                       && hexStart + hexLength < content.Length
                       && Uri.IsHexDigit(content[hexStart + hexLength]))
                {
                    hexLength++;
                }

                if (hexLength > 0
                    && byte.TryParse(
                        content.AsSpan(hexStart, hexLength),
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture,
                        out var parsed))
                {
                    bytes.Add(parsed);
                    index = hexStart + hexLength - 1;
                    continue;
                }
            }

            var decodedEscape = escaped switch
            {
                '0' => (byte)0x00,
                'a' => (byte)0x07,
                'b' => (byte)0x08,
                'f' => (byte)0x0c,
                'n' => (byte)0x0a,
                'r' => (byte)0x0d,
                't' => (byte)0x09,
                'v' => (byte)0x0b,
                '"' => (byte)'"',
                '?' => (byte)'?',
                '\'' => (byte)'\'',
                '\\' => (byte)'\\',
                _ => (byte?)null,
            };
            if (decodedEscape.HasValue)
            {
                bytes.Add(decodedEscape.Value);
                index++;
                continue;
            }

            // Be lenient with hand-edited files. QSettings writes a literal
            // backslash as "\\\\", but older launcher builds and user fixes can
            // contain an unescaped Windows separator inside @ByteArray(...).
            bytes.Add((byte)'\\');
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    internal static string EncodeQtByteArray(string value)
    {
        var builder = new StringBuilder("@ByteArray(");
        var escapeNextHexDigit = false;
        var needsQuotes = false;
        foreach (var valueByte in Encoding.UTF8.GetBytes(value))
        {
            // QSettings consumes consecutive hexadecimal digits after \x. If the
            // next real byte is also 0-9/A-F, it must start its own escape.
            if (escapeNextHexDigit && IsAsciiHexDigit(valueByte))
            {
                AppendHexEscape(builder, valueByte);
                continue;
            }

            escapeNextHexDigit = false;
            if (valueByte is (byte)';' or (byte)',' or (byte)'=')
            {
                needsQuotes = true;
            }

            switch (valueByte)
            {
                case 0x00:
                    builder.Append("\\0");
                    escapeNextHexDigit = true;
                    break;
                case 0x07:
                    builder.Append("\\a");
                    break;
                case 0x08:
                    builder.Append("\\b");
                    break;
                case 0x0c:
                    builder.Append("\\f");
                    break;
                case 0x0a:
                    builder.Append("\\n");
                    break;
                case 0x0d:
                    builder.Append("\\r");
                    break;
                case 0x09:
                    builder.Append("\\t");
                    break;
                case 0x0b:
                    builder.Append("\\v");
                    break;
                case (byte)'"':
                    builder.Append("\\\"");
                    break;
                case (byte)'\\':
                    builder.Append("\\\\");
                    break;
                case <= 0x1f or >= 0x7f:
                    AppendHexEscape(builder, valueByte);
                    escapeNextHexDigit = true;
                    break;
                default:
                    builder.Append((char)valueByte);
                    break;
            }
        }

        var encoded = builder.Append(')').ToString();
        return needsQuotes ? $"\"{encoded}\"" : encoded;
    }

    private static bool IsAsciiHexDigit(byte value) =>
        value is >= (byte)'0' and <= (byte)'9'
            or >= (byte)'A' and <= (byte)'F'
            or >= (byte)'a' and <= (byte)'f';

    private static void AppendHexEscape(StringBuilder builder, byte value)
    {
        builder.Append("\\x");
        builder.Append(value.ToString("x", CultureInfo.InvariantCulture));
    }
}
