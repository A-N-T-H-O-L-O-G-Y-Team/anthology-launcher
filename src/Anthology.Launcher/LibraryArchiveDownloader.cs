using Anthology.Contracts;
using Anthology.Update.Core;
using System.Globalization;
using System.IO;
using System.Net.Http;

namespace Anthology.Launcher;

internal sealed class LibraryArchiveDownloader(HttpClient httpClient)
{
    internal async Task<string> DownloadAsync(ContentDocument content, string folder,
        string? preferredProvider, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var download = content.Download ?? throw new InvalidOperationException("У материала нет файла для загрузки.");
        var name = AddonArchiveName.Validate(download.FileName);
        Directory.CreateDirectory(folder);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var temporary = Path.Combine(Path.GetFullPath(folder), $".anthology-download-{Guid.NewGuid():N}");
        try
        {
            for (var index = 0; index < 10_000; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = index == 0 ? name : $"{stem} ({index.ToString(CultureInfo.InvariantCulture)}){extension}";
                var destination = PathSafety.ResolveUnderRoot(folder, candidate);
                if (Path.Exists(destination))
                {
                    var existing = new FileInfo(destination);
                    if (existing.Exists && !existing.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        && existing.Length == download.Size
                        && string.Equals(await ArtifactHash.ComputeSha256Async(destination, cancellationToken),
                            download.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        progress?.Report(new DownloadProgress(download.Size, download.Size, "cache"));
                        return destination;
                    }
                    continue;
                }

                if (!File.Exists(temporary))
                {
                    var package = new PackageManifest($"content-{content.Id}", content.Title, "content",
                        PackageKind.Mod, "mods", "archive", download.Size, download.Sha256, download.Mirrors, [name]);
                    await new ArtifactDownloader(httpClient).DownloadAsync(package, temporary, progress,
                        preferredProvider, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporary, destination, overwrite: false);
                    return destination;
                }
                catch (IOException) when (Path.Exists(destination))
                {
                    // A browser or another launcher instance used the same name meanwhile.
                }
            }
            throw new IOException("Не удалось подобрать свободное имя файла в папке загрузок.");
        }
        finally
        {
            foreach (var path in new[] { temporary, temporary + ".partial" })
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
