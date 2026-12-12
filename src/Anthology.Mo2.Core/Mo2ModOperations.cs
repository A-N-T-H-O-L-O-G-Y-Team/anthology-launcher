using System.Text;
using System.Text.RegularExpressions;

namespace Anthology.Mo2.Core;

public static class Mo2ModOperations
{
    public static void Rename(string root, string oldName, string newName)
    {
        ValidateName(oldName); ValidateName(newName);
        if (oldName == newName) return;
        var mods = GameConfigurationFiles.ResolveDirectory(root, "mod_directory", "mods");
        var source = Child(mods, oldName); var target = Child(mods, newName);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("Мод не найден: " + oldName);
        var caseOnly = source.Equals(target, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (Directory.Exists(target) || File.Exists(target))) throw new IOException("Мод с таким именем уже существует.");
        var profiles = GameConfigurationFiles.ResolveDirectory(root, "profiles_directory", "profiles");
        GameConfigurationPresetStore.SafePath(profiles);
        var edits = new List<(string Path, byte[] Before, byte[] After, string Backup)>();
        foreach (var directory in Directory.EnumerateDirectories(profiles))
        {
            var path = Path.Combine(directory, "modlist.txt");
            GameConfigurationPresetStore.SafePath(path);
            if (!File.Exists(path)) continue;
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new IOException("Слишком большой modlist.txt.");
            var before = File.ReadAllBytes(path);
            var text = new UTF8Encoding(false, true).GetString(before);
            if (!caseOnly && Regex.IsMatch(text, @"(?m)^\uFEFF?[+*-]" + Regex.Escape(newName) + @"\r?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new IOException("Имя уже используется в профиле: " + Path.GetFileName(directory));
            if (Regex.IsMatch(text, @"(?m)^\uFEFF?\*" + Regex.Escape(oldName) + @"\r?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidOperationException("Неуправляемый мод переименовывать нельзя.");
            var changed = Regex.Replace(text, @"(?m)^(\uFEFF?[+-])" + Regex.Escape(oldName) + @"(?=\r?$)",
                match => match.Groups[1].Value + newName, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (text == changed) continue;
            edits.Add((path, before, Encoding.UTF8.GetBytes(changed),
                path + ".anthology-backup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")));
        }
        foreach (var edit in edits) GameConfigurationPresetStore.WriteBytes(edit.Backup, edit.Before, false);
        var moved = false; var written = new List<(string Path, byte[] Bytes)>();
        var intermediate = Child(mods, ".anthology-rename-" + Guid.NewGuid().ToString("N"));
        try
        {
            // All move targets are validated immediate children of the mod directory.
            Directory.Move(source, caseOnly ? intermediate : target);
            moved = true;
            if (caseOnly) Directory.Move(intermediate, target);
            foreach (var edit in edits)
            {
                if (!File.ReadAllBytes(edit.Path).AsSpan().SequenceEqual(edit.Before)) throw new IOException("Профиль изменился во время переименования.");
                GameConfigurationPresetStore.WriteBytes(edit.Path, edit.After, true);
                written.Add((edit.Path, edit.Before));
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var edit in written.AsEnumerable().Reverse())
                try { GameConfigurationPresetStore.WriteBytes(edit.Path, edit.Bytes, true); } catch (Exception ex) { errors.Add(ex); }
            if (moved)
                try { Directory.Move(Directory.Exists(intermediate) ? intermediate : target, source); } catch (Exception ex) { errors.Add(ex); }
            throw new IOException("Переименование не завершено; исходные списки сохранены рядом с modlist.txt в .anthology-backup.", new AggregateException(errors));
        }
    }

    public static string SetHidden(string root, string? gameRoot, string file, bool hidden)
    {
        var full = Path.GetFullPath(file);
        var allowed = new[] { GameConfigurationFiles.ResolveDirectory(root, "mod_directory", "mods"),
            GameConfigurationFiles.ResolveDirectory(root, "overwrite_directory", "overwrite"), gameRoot };
        if (!allowed.OfType<string>().Where(Directory.Exists).Any(directory =>
                full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Файл находится вне игры, модов и overwrite.");
        GameConfigurationPresetStore.SafePath(full);
        if (!File.Exists(full)) throw new FileNotFoundException("Файл не найден.", full);
        var isHidden = full.EndsWith(".mohidden", StringComparison.OrdinalIgnoreCase);
        if (isHidden == hidden) return full;
        var target = hidden ? full + ".mohidden" : full[..^".mohidden".Length];
        GameConfigurationPresetStore.SafePath(target);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Файл назначения уже существует; ничего не перезаписано.");
        File.Move(full, target);
        return target;
    }

    private static string Child(string root, string name)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(parent, name));
        if (!Path.GetDirectoryName(path)!.Equals(parent, StringComparison.OrdinalIgnoreCase)) throw new IOException("Путь выходит из папки модов.");
        GameConfigurationPresetStore.SafePath(path);
        return path;
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') || name is "." or ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\')
            || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("Некорректное имя мода.");
    }
}
