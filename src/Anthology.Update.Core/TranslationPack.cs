using System.Text.RegularExpressions;
using Anthology.Contracts;

namespace Anthology.Update.Core;

public static partial class TranslationPack
{
    public const string PackageId = "anthology-offline-translation";
    public const string DirectoryName = "translation-v1";
    public const string ManifestPath = DirectoryName + "/manifest.json";
    public const string InstallRoot = "tools";
    public const long MaximumArchiveBytes = 2L * 1024 * 1024 * 1024;

    public static string ResolveManifestSource(string launcherManifestSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcherManifestSource);
        if (EncodedLauncherManifest().IsMatch(launcherManifestSource))
            return EncodedLauncherManifest().Replace(launcherManifestSource, Uri.EscapeDataString(ManifestPath), 1);
        if (LauncherManifest().IsMatch(launcherManifestSource))
        {
            var separator = launcherManifestSource.Contains('\\') ? '\\' : '/';
            return LauncherManifest().Replace(launcherManifestSource, ManifestPath.Replace('/', separator), 1);
        }
        throw new InvalidDataException("Не настроен адрес манифеста офлайн-перевода.");
    }

    public static bool IsPackFile(string path)
    {
        var relative = PathSafety.NormalizeRelativePath(path);
        return relative.Equals("LICENSES.txt", StringComparison.OrdinalIgnoreCase) ||
            (relative.StartsWith("model/", StringComparison.OrdinalIgnoreCase) ||
             relative.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase))
            && !relative.Contains("/__pycache__/", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(relative).ToLowerInvariant() is not (".pyc" or ".pyo" or ".sqlite" or ".log");
    }

    public static PackageManifest Validate(SignedUpdateManifest manifest)
    {
        ManifestValidator.ValidateAndThrow(manifest);
        if (manifest.Payload.Packages is not [var package] || package.Id != PackageId
            || package.Kind != PackageKind.Tool || package.InstallRoot != InstallRoot || package.ArchiveFormat != "zip"
            || package.LooseFiles is not null || package.UpdateMode != PackageUpdateMode.ManagedExact
            || package.PruneInstallRoot || package.DeletedFiles is { Count: > 0 } || package.DeletedDirectories is { Count: > 0 }
            || package.PreservedPaths is { Count: > 0 } || package.Size is <= 0 or > MaximumArchiveBytes
            || package.Version != manifest.Payload.Version || package.Version.Length != 64 || !package.Version.All(Uri.IsHexDigit)
            || package.Files.Any(path => !IsPackFile(path))
            || !package.Files.Contains("model/catalog.json", StringComparer.Ordinal)
            || !package.Files.Contains("runtime/python.exe", StringComparer.Ordinal))
            throw new InvalidDataException("Манифест офлайн-перевода содержит неверный пакет или путь.");
        return package;
    }

    public static async Task<string?> ReadVersionAsync(string root, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        var inventory = await ReadInventoryAsync(root, files, cancellationToken);
        return inventory is null ? null : LoosePackageHash.ComputeSha256(inventory);
    }

    public static async Task<IReadOnlyList<PackageLooseFile>?> ReadInventoryAsync(
        string root, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        var inventory = new List<PackageLooseFile>();
        foreach (var relative in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = PathSafety.ResolveUnderRoot(root, relative);
            var info = new FileInfo(path);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;
            inventory.Add(new PackageLooseFile(relative, info.Length,
                await ArtifactHash.ComputeSha256Async(path, cancellationToken)));
        }
        return inventory;
    }

    [GeneratedRegex(@"(?:^|(?<=[/\\=]))(?:modern(?:-v2)?[/\\])?manifest\.json(?=$|[?&#])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LauncherManifest();

    [GeneratedRegex(@"(?<=%2f)(?:modern(?:-v2)?%2f)?manifest\.json(?=$|[&#])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EncodedLauncherManifest();
}