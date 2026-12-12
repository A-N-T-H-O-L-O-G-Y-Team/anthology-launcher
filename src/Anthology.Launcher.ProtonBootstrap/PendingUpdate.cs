using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Anthology.Launcher.ProtonBootstrap;

internal static class PendingUpdate
{
    internal static string Descriptor(string root) => Path.Combine(root, "Update", "LauncherPending", "launcher-update.json");

    internal static bool Apply(string root)
    {
        root = Path.GetFullPath(root);
        var descriptor = Descriptor(root);
        if (!File.Exists(descriptor)) return false;
        AssertNoLinks(descriptor, root);
        if (new FileInfo(descriptor).Length > 64 * 1024) throw new InvalidDataException("Update descriptor is too large.");
        using var json = JsonDocument.Parse(File.ReadAllBytes(descriptor));
        var data = json.RootElement;
        if (data.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("Unsupported launcher update.");
        var name = data.GetProperty("payloadFile").GetString() ?? "";
        var hash = data.GetProperty("sha256").GetString() ?? "";
        if (Path.GetFileName(name) != name || name.IndexOfAny(['/', '\\', ':']) >= 0
            || !name.StartsWith("anthology-launcher-payload-", StringComparison.Ordinal) || !name.EndsWith(".zip", StringComparison.Ordinal)
            || hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException("Invalid launcher update descriptor.");
        var payload = Path.Combine(Path.GetDirectoryName(descriptor)!, name);
        AssertNoLinks(payload, root);
        using var input = new FileStream(payload, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(input)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Launcher update SHA-256 mismatch.");
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var stage = Path.Combine(root, "Update", ".proton-update-" + Guid.NewGuid().ToString("N"));
        AssertNoLinks(stage, root);
        var plans = new List<(ZipArchiveEntry Entry, string Relative, string Destination)>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        if (zip.Entries.Count > 250000) throw new InvalidDataException("Too many archive entries.");
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/').TrimEnd('/');
            if (path.Length == 0) continue;
            var destination = ResolveRuntimePath(root, path);
            if (!unique.Add(destination) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Duplicate or linked archive entry: " + path);
            AssertNoLinks(destination, root);
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue;
            expanded = checked(expanded + entry.Length);
            if (expanded > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("Launcher update exceeds 2 GiB.");
            plans.Add((entry, path, destination));
        }
        if (plans.Count == 0) throw new InvalidDataException("Empty launcher update.");
        Directory.CreateDirectory(stage);
        var changed = new List<(string Destination, string? Backup)>();
        var keepStage = false;
        try
        {
            foreach (var plan in plans)
            {
                var source = Path.Combine(stage, "new", plan.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                plan.Entry.ExtractToFile(source);
            }
            foreach (var plan in plans)
            {
                AssertNoLinks(plan.Destination, root);
                var backup = File.Exists(plan.Destination) ? Path.Combine(stage, "old", plan.Relative) : null;
                if (backup is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(plan.Destination, backup);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(plan.Destination)!);
                // Same-volume rename. A locked file fails before it is added to the changed list.
                File.Move(Path.Combine(stage, "new", plan.Relative), plan.Destination, overwrite: true);
                changed.Add((plan.Destination, backup));
            }
            File.Delete(descriptor); // Commit only after every runtime file was installed.
        }
        catch
        {
            foreach (var item in changed.AsEnumerable().Reverse())
            {
                try
                {
                    if (item.Backup is null) File.Delete(item.Destination);
                    else File.Move(item.Backup, item.Destination, overwrite: true);
                }
                catch (IOException) { keepStage = true; }
                catch (UnauthorizedAccessException) { keepStage = true; }
            }
            if (keepStage) throw new IOException("Rollback requires recovery from: " + stage);
            throw;
        }
        finally
        {
            if (!keepStage)
                try { Directory.Delete(stage, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
        zip.Dispose(); input.Dispose();
        try { File.Delete(payload); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return true;
    }

    internal static string ResolveRuntimePath(string root, string relative)
    {
        var parts = relative.Split('/');
        // Python dependencies keep their bundled language tables in nested data directories.
        var isTranslationDependency = relative.StartsWith("App/Translation/runtime/Lib/site-packages/", StringComparison.OrdinalIgnoreCase);
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ')
                || p.IndexOfAny([':', '<', '>', '"', '|', '?', '*', '\\']) >= 0 || p.Any(char.IsControl))
            || !(relative == "App" || relative.StartsWith("App/", StringComparison.OrdinalIgnoreCase)
                || relative == "Services" || relative == "Services/CommunityApi" || relative.StartsWith("Services/CommunityApi/", StringComparison.OrdinalIgnoreCase))
            || parts.Any(p => new[] { "Linux", "Logs", "Cache", "WebView2", "Keys", "Backups" }.Contains(p, StringComparer.OrdinalIgnoreCase)
                || !isTranslationDependency && p.Equals("Data", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Unsafe launcher update path: " + relative);
        var target = Path.GetFullPath(Path.Combine(root, relative));
        if (!target.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Launcher update escaped its root.");
        return target;
    }

    internal static void AssertNoLinks(string path, string root)
    {
        var boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var current = Path.GetFullPath(path);
        if (current != boundary && !current.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Path escaped the launcher root.");
        while (current.Length >= boundary.Length)
        {
            if ((File.Exists(current) || Directory.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Link in launcher update path: " + current);
            if (current.Equals(boundary, StringComparison.OrdinalIgnoreCase)) break;
            current = Path.GetDirectoryName(current)!;
        }
    }
}
