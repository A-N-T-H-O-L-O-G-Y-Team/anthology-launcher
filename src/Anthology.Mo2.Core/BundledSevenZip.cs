using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Anthology.Mo2.Core;

// A fixed application-owned executable: never resolve an archiver from a mod,
// the working directory or PATH. Windows + Wine use the same UTF-8 protocol.
internal static class BundledSevenZip
{
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "Tools", "7zip", "7za.exe");
    internal static bool Available => OperatingSystem.IsWindows() && File.Exists(Executable);

    internal static IReadOnlyList<ArchiveFileEntry> ReadFileEntries(string archive, CancellationToken token)
    {
        var output = Run(["l", "-t7z", "-slt", "-ba", "-sccUTF-8", "-p-", "--", Path.GetFullPath(archive)], token);
        var files = new List<ArchiveFileEntry>();
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        long totalPaths = 0;
        var count = 0;
        foreach (var line in output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Append(""))
        {
            token.ThrowIfCancellationRequested();
            if (line.Length == 0) { Flush(); continue; }
            var split = line.IndexOf(" = ", StringComparison.Ordinal);
            if (split < 0) throw new InvalidDataException("Некорректный список файлов 7-Zip.");
            if (!properties.TryAdd(line[..split], line[(split + 3)..])) throw new InvalidDataException("Неоднозначные свойства файла 7z.");
        }
        return files;

        void Flush()
        {
            if (properties.Count == 0) return;
            ArchiveFileAccess.EnsureEntryLimit(++count);
            if (!properties.TryGetValue("Path", out var source)) throw new InvalidDataException("Нет пути файла 7z.");
            var path = ArchiveFileAccess.NormalizeFilePath(source.TrimEnd('/', '\\'));
            ArchiveFileAccess.EnsurePathBudget(ref totalPaths, path);
            var attributes = properties.GetValueOrDefault("Attributes", "");
            if (properties.GetValueOrDefault("Encrypted") == "+") throw new InvalidDataException("Архив защищён паролем. Сначала распакуйте его вручную.");
            if (properties.ContainsKey("Symbolic Link") || properties.ContainsKey("Hard Link")
                || properties.ContainsKey("Reparse") || attributes.Contains('L')
                || attributes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(a => a.Length == 10 && a[0] != '-' && a[0] != 'd'))
                throw new InvalidDataException("Ссылки и специальные элементы в архиве не поддерживаются: " + path);
            if (properties.GetValueOrDefault("Folder") != "+" && !attributes.StartsWith('D'))
            {
                if (!long.TryParse(properties.GetValueOrDefault("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size < 0)
                    throw new InvalidDataException("Некорректный размер файла 7z: " + path);
                files.Add(new(path, source, size));
            }
            properties.Clear();
        }
    }

    internal static void ExtractFiles(string archive, IReadOnlyCollection<ArchiveFileEntry> entries, string destination, CancellationToken token)
    {
        var selection = Path.Combine(Path.GetDirectoryName(destination)!, ".__anthology_7zip_" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            foreach (var entry in entries)
                if (entry.SourcePath.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new InvalidDataException("Недопустимое имя в архиве.");
            File.WriteAllLines(selection, entries.Select(e => e.SourcePath), new UTF8Encoding(false));
            Run(["x", "-t7z", "-y", "-aos", "-spd", "-scsUTF-8", "-sccUTF-8", "-p-", "-o" + destination,
                "-i@" + selection, "--", Path.GetFullPath(archive)], token);
        }
        finally { if (File.Exists(selection)) File.Delete(selection); }
    }

    private static string Run(IReadOnlyList<string> arguments, CancellationToken token) => RunAsync(arguments, token).GetAwaiter().GetResult();
    private static async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = new UTF8Encoding(false, true) };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить встроенный 7-Zip.");
        process.StandardInput.Close();
        var output = ReadBounded(process.StandardOutput, 64 * 1024 * 1024, token);
        var error = ReadBounded(process.StandardError, 1024 * 1024, token);
        var exit = process.WaitForExitAsync(token);
        try
        {
            var pending = new HashSet<Task> { output, error, exit };
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done); await done.ConfigureAwait(false);
            }
            if (process.ExitCode != 0) throw new InvalidDataException($"7-Zip: ошибка {process.ExitCode}. {(await error.ConfigureAwait(false)).Trim()}");
            return await output.ConfigureAwait(false);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { await Task.WhenAll(output, error, exit).ConfigureAwait(false); } catch { }
            throw;
        }
    }
    private static async Task<string> ReadBounded(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder(); var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (text.Length > limit - read) throw new InvalidDataException("Вывод 7-Zip превышает безопасный предел.");
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }
}
