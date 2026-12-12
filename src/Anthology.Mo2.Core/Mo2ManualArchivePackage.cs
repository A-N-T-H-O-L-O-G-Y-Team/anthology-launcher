namespace Anthology.Mo2.Core;

public sealed record Mo2ArchiveDirectory(
    string Path,
    int FileCount,
    long ExpandedBytes);

public sealed record Mo2ArchiveVariant(string Path, bool WrapInGamedata, int FileCount);

public sealed class Mo2ManualArchivePackage : IDisposable
{
    internal static readonly HashSet<string> ResourceDirectories = new(
        ["configs", "scripts", "textures", "meshes", "shaders", "sounds", "levels", "spawns", "anims", "fonts", "particles"], StringComparer.OrdinalIgnoreCase);
    private readonly FileStream _archiveLease;
    private readonly Dictionary<string, Mo2ArchiveVariant> _variants = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    internal Mo2ManualArchivePackage(
        string archivePath,
        IReadOnlyList<ArchiveFileEntry> entries,
        IReadOnlyList<Mo2ArchiveDirectory> directories,
        string suggestedRoot,
        FileStream archiveLease)
    {
        ArchivePath = archivePath;
        Entries = entries;
        Directories = directories;
        SuggestedRoot = suggestedRoot;
        _archiveLease = archiveLease;
        FileCount = entries.Count;
        ExpandedBytes = directories.Count == 0 ? 0 : directories[0].ExpandedBytes;
        var children = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var parts = entry.Path.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var parent = string.Join('/', parts.Take(i));
                if (!children.TryGetValue(parent, out var names)) children[parent] = names = new(StringComparer.OrdinalIgnoreCase);
                names.Add(parts[i]);
            }
        }
        foreach (var directory in directories)
        {
            if (!children.TryGetValue(directory.Path, out var top)) continue;
            var gamedata = directory.Path.Split('/').Last().Equals("gamedata", StringComparison.OrdinalIgnoreCase);
            var dataRoot = top.Contains("gamedata") || top.Contains("db") || top.Contains("bin");
            if (gamedata || dataRoot || top.Overlaps(ResourceDirectories))
                _variants[directory.Path] = new(directory.Path, gamedata || !dataRoot, directory.FileCount);
        }
        // Only collapse equivalent data subdirectories. A parent with base
        // gamedata must not hide independent Optional/HD or patch packages.
        Variants = _variants.Values.Where(item => !_variants.Keys.Any(parent => parent != item.Path
                && IsPayloadDescendant(parent, item.Path)))
            .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsPayloadDescendant(string parent, string child)
    {
        if (parent.Length > 0 && !child.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase)) return false;
        var relative = parent.Length == 0 ? child : child[(parent.Length + 1)..];
        var first = relative.Split('/')[0];
        return first.Equals("gamedata", StringComparison.OrdinalIgnoreCase) || first.Equals("db", StringComparison.OrdinalIgnoreCase)
            || first.Equals("bin", StringComparison.OrdinalIgnoreCase) || ResourceDirectories.Contains(first);
    }

    internal bool IsVariantPayload(string root, string entry)
    {
        var variant = DescribeVariant(root)!;
        if (root.Split('/').Last().Equals("gamedata", StringComparison.OrdinalIgnoreCase)) return true;
        var relative = root.Length == 0 ? entry : entry[(root.Length + 1)..];
        if (!relative.Contains('/')) return true; // accompanying metadata/readme
        var first = relative.Split('/')[0];
        return variant.WrapInGamedata ? ResourceDirectories.Contains(first)
            : first.Equals("gamedata", StringComparison.OrdinalIgnoreCase) || first.Equals("db", StringComparison.OrdinalIgnoreCase)
              || first.Equals("bin", StringComparison.OrdinalIgnoreCase);
    }

    public string ArchivePath { get; }

    public IReadOnlyList<Mo2ArchiveDirectory> Directories { get; }

    public string SuggestedRoot { get; }
    public IReadOnlyList<Mo2ArchiveVariant> Variants { get; }

    public Mo2ArchiveVariant? DescribeVariant(string root)
    {
        root = FomodPath.NormalizeRelativePath(root, allowEmpty: true);
        return _variants.GetValueOrDefault(root);
    }

    public int FileCount { get; }

    public long ExpandedBytes { get; }

    internal IReadOnlyList<ArchiveFileEntry> Entries { get; }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _archiveLease.Dispose();
    }
}
