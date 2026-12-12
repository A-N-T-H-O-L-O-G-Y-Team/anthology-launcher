using Anthology.Contracts;

namespace Anthology.Update.Core;

/// <summary>
/// Downloads and verifies ordinary package files into a disposable staging
/// directory. Files are never written directly into the live game tree.
/// </summary>
public sealed class LoosePackageDownloader
{
    public const int DefaultMaximumParallelDownloads = 4;
    public const int DefaultMaximumAttempts = 3;
    private const int SmallModpackParallelDownloads = 8;
    private const long SmallModpackFileSize = 64 * 1024;

    private readonly HttpClient _httpClient;
    private readonly IReadOnlyList<IMirrorResolver>? _resolvers;
    private readonly int? _maximumParallelDownloads;
    private readonly int _maximumAttempts;

    public LoosePackageDownloader(
        HttpClient httpClient,
        IEnumerable<IMirrorResolver>? resolvers = null,
        int? maximumParallelDownloads = null,
        int maximumAttempts = DefaultMaximumAttempts)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (maximumParallelDownloads is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1, nameof(maximumParallelDownloads));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 16, nameof(maximumParallelDownloads));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumAttempts, 10);
        _httpClient = httpClient;
        _resolvers = resolvers?.ToArray();
        _maximumParallelDownloads = maximumParallelDownloads;
        _maximumAttempts = maximumAttempts;
    }

    public async Task DownloadAsync(
        PackageManifest package,
        string stagingRoot,
        IReadOnlyCollection<string> filesToDownload,
        IProgress<DownloadProgress>? progress = null,
        string? preferredProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingRoot);
        ArgumentNullException.ThrowIfNull(filesToDownload);
        if (package.LooseFiles is null)
        {
            throw new ArgumentException("Package does not contain loose-file metadata.", nameof(package));
        }

        var entries = package.LooseFiles.ToDictionary(
            file => PathSafety.NormalizeRelativePath(file.Path),
            StringComparer.OrdinalIgnoreCase);
        var selected = filesToDownload
            .Select(PathSafety.NormalizeRelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => entries.TryGetValue(path, out var entry)
                ? entry with { Path = path }
                : throw new InvalidDataException($"Loose package '{package.Id}' does not declare '{path}'."))
            .ToArray();
        var root = Path.GetFullPath(stagingRoot);
        Directory.CreateDirectory(root);
        if (selected.Length == 0)
        {
            return;
        }

        var totalBytes = selected.Aggregate(0L, static (total, file) => checked(total + file.Size));
        var reportedBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var totalReportedBytes = 0L;
        var progressLock = new object();
        var downloader = new ArtifactDownloader(_httpClient, _resolvers);
        if (_maximumParallelDownloads is null && package.Kind == PackageKind.Modpack)
        {
            var smallFiles = selected.Where(file => file.Size <= SmallModpackFileSize).ToArray();
            if (smallFiles.Length >= SmallModpackParallelDownloads)
            {
                // Bulk transfers keep their usual limit. A separate phase for
                // small files can overlap more of the per-file request latency.
                await DownloadBatchAsync(selected.Where(file => file.Size > SmallModpackFileSize),
                    DefaultMaximumParallelDownloads);
                await DownloadBatchAsync(smallFiles, SmallModpackParallelDownloads);
                return;
            }
        }

        await DownloadBatchAsync(selected, _maximumParallelDownloads ?? DefaultMaximumParallelDownloads);

        Task DownloadBatchAsync(IEnumerable<PackageLooseFile> files, int limit) =>
            Parallel.ForEachAsync(files, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = limit,
            }, DownloadFileAsync);

        async ValueTask DownloadFileAsync(PackageLooseFile file, CancellationToken token)
        {
            var destination = PathSafety.ResolveUnderRoot(root, file.Path);
            var mirrors = ResolveMirrors(package, file);
            var singleFilePackage = new PackageManifest(
                package.Id,
                package.DisplayName,
                package.Version,
                package.Kind,
                package.InstallRoot,
                "raw",
                file.Size,
                file.Sha256,
                mirrors,
                [file.Path]);
            var fileProgress = progress is null
                ? null
                : new InlineProgress<DownloadProgress>(value =>
                {
                    lock (progressLock)
                    {
                        reportedBytes.TryGetValue(file.Path, out var previous);
                        var next = Math.Max(previous, Math.Min(file.Size, value.DownloadedBytes));
                        reportedBytes[file.Path] = next;
                        totalReportedBytes += next - previous;
                        // Serialize reports as well as totals: parallel workers
                        // must not send an older aggregate after a newer one.
                        progress.Report(value with { DownloadedBytes = totalReportedBytes, TotalBytes = totalBytes, FilePath = file.Path });
                    }
                });

            Exception? lastError = null;
            var attempts = 0;
            for (var attempt = 1; attempt <= _maximumAttempts; attempt++)
            {
                attempts = attempt;
                token.ThrowIfCancellationRequested();
                try
                {
                    await downloader.DownloadAsync(
                        singleFilePackage,
                        destination,
                        fileProgress,
                        preferredProvider,
                        token);
                    lock (progressLock)
                    {
                        reportedBytes.TryGetValue(file.Path, out var previous);
                        totalReportedBytes += file.Size - previous;
                        reportedBytes[file.Path] = file.Size;
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception) when (exception is AggregateException
                                                   or HttpRequestException
                                                   or IOException
                                                   or InvalidDataException
                                                   or NotSupportedException
                                                   or UnauthorizedAccessException)
                {
                    lastError = exception;
                    if (IsTerminalGoogleFailure(exception))
                    {
                        var remaining = singleFilePackage.Mirrors.Where(mirror =>
                            !GoogleDriveDownloadClient.IsGoogleDriveUrl(mirror.Url)).ToArray();
                        if (remaining.Length == 0)
                            break;
                        singleFilePackage = singleFilePackage with { Mirrors = remaining };
                    }
                    if (attempt < _maximumAttempts)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), token);
                    }
                }
            }

            throw new LooseFileDownloadException(file.Path, attempts, lastError);
        }
    }

    private static bool IsTerminalGoogleFailure(Exception exception) =>
        exception is GoogleDriveDownloadException
        || exception is AggregateException aggregate && aggregate.InnerExceptions.Any(IsTerminalGoogleFailure)
        || exception.InnerException is not null && IsTerminalGoogleFailure(exception.InnerException);

    public static IReadOnlyList<MirrorManifest> ResolveMirrors(
        PackageManifest package,
        PackageLooseFile file)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(file);
        var normalizedPath = PathSafety.NormalizeRelativePath(file.Path);
        var escapedPath = string.Join('/', normalizedPath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        var templatedMirrors = package.Mirrors
            .Where(mirror => mirror.Url.Contains("{path}", StringComparison.OrdinalIgnoreCase))
            .Select(mirror =>
        {
            return mirror with
            {
                Url = mirror.Url.Replace("{path}", escapedPath, StringComparison.OrdinalIgnoreCase),
            };
        });

        // Per-file links (for example Google Drive file IDs) extend the package
        // folder mirrors instead of replacing them. This keeps Yandex as a real
        // fallback while still allowing providers that require an exact URL for
        // every object.
        var resolved = (file.Mirrors ?? [])
            .Concat(templatedMirrors)
            .DistinctBy(
                mirror => $"{mirror.Provider.Trim().ToLowerInvariant()}\0{mirror.Url.Trim()}",
                StringComparer.OrdinalIgnoreCase)
            .OrderBy(mirror => mirror.Priority)
            .ToArray();
        if (resolved.Length == 0)
            throw new InvalidDataException($"Loose package '{package.Id}' has no usable mirror for '{normalizedPath}'. Folder mirrors require a '{{path}}' placeholder.");
        return resolved;
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
