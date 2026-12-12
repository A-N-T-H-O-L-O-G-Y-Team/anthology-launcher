using System.Net;
using System.Net.Http.Headers;
using Anthology.Contracts;

namespace Anthology.Update.Core;

public enum DownloadPhase { Transferring, Resolving, Connecting, SwitchingMirror }
public enum DownloadFailure { None, Timeout, Quota, Unavailable }

public sealed record DownloadProgress(long DownloadedBytes, long TotalBytes, string Provider)
{
    public DownloadPhase Phase { get; init; }
    public string? FilePath { get; init; }
    public DownloadFailure Failure { get; init; }
}

public sealed record DownloadResult(string Path, string Provider, bool Resumed);

public sealed class ArtifactDownloader
{
    private readonly HttpClient _httpClient;
    private readonly IReadOnlyList<IMirrorResolver> _resolvers;
    public static readonly TimeSpan DefaultNetworkIdleTimeout = TimeSpan.FromSeconds(45);
    private readonly TimeSpan _networkIdleTimeout;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _retryAfter = new(StringComparer.OrdinalIgnoreCase);

    public ArtifactDownloader(HttpClient httpClient, IEnumerable<IMirrorResolver>? resolvers = null)
        : this(httpClient, resolvers, DefaultNetworkIdleTimeout) { }

    public ArtifactDownloader(HttpClient httpClient, IEnumerable<IMirrorResolver>? resolvers, TimeSpan networkIdleTimeout)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (networkIdleTimeout <= TimeSpan.Zero || networkIdleTimeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(networkIdleTimeout));
        _networkIdleTimeout = networkIdleTimeout;
        _httpClient = httpClient;
        _resolvers = resolvers?.ToArray()
            ??
            [
                new YandexDiskMirrorResolver(httpClient),
                new GoogleDrivePublicFolderResolver(httpClient),
                new WebShareMirrorResolver(),
                new LocalFileMirrorResolver(),
                new DirectMirrorResolver(),
            ];
    }

    public async Task<DownloadResult> DownloadAsync(
        PackageManifest package,
        string destination,
        IProgress<DownloadProgress>? progress = null,
        string? preferredProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        cancellationToken.ThrowIfCancellationRequested();
        // There are no bytes to fetch for a signed empty file. Validate its
        // canonical hash before touching a checkpoint or the destination; then
        // materialize it atomically instead of treating a missing .partial as a
        // completed zero-byte download. This also works for an offline mirror.
        if (package.Size == 0)
        {
            const string emptyHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
            if (!string.Equals(package.Sha256, emptyHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid SHA-256 for empty file '{package.Id}'.");
            var emptyDestination = Path.GetFullPath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(emptyDestination)!);
            var emptyPartial = emptyDestination + ".partial";
            await File.WriteAllBytesAsync(emptyPartial, [], cancellationToken);
            if (!string.Equals(await ArtifactHash.ComputeSha256Async(emptyPartial, cancellationToken), emptyHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Empty file '{package.Id}' changed before verification.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(emptyPartial, emptyDestination, true);
            progress?.Report(new DownloadProgress(0, 0, "manifest"));
            return new DownloadResult(emptyDestination, "manifest", false);
        }
        var destinationFullPath = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationFullPath)!);
        var partialPath = destinationFullPath + ".partial";
        var failures = new List<Exception>();

        // A complete checkpoint is reusable only after verification. Discard a
        // corrupt one before choosing a mirror, so a single healthy source can
        // repair it without consuming the entire attempt on stale local bytes.
        if (File.Exists(partialPath) && new FileInfo(partialPath).Length >= package.Size)
        {
            if (new FileInfo(partialPath).Length == package.Size
                && string.Equals(await ArtifactHash.ComputeSha256Async(partialPath, cancellationToken),
                    package.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(partialPath, destinationFullPath, true);
                progress?.Report(new DownloadProgress(package.Size, package.Size, "cache"));
                return new DownloadResult(destinationFullPath, "cache", true);
            }
            File.Delete(partialPath);
        }

        var mirrors = package.Mirrors
            .OrderBy(item => _retryAfter.TryGetValue(item.Provider, out var after) && after > DateTimeOffset.UtcNow ? 1 : 0)
            .ThenBy(item => IsPreferred(item.Provider, preferredProvider) ? 0 : 1)
            .ThenBy(item => item.Priority)
            .ToArray();
        foreach (var mirror in mirrors)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReportPhase(DownloadPhase.Resolving, mirror.Provider);
                var resolver = _resolvers.FirstOrDefault(item => item.CanResolve(mirror))
                    ?? throw new NotSupportedException($"No resolver for provider '{mirror.Provider}'.");
                var uri = await NetworkAsync(token => resolver.ResolveAsync(mirror, token).AsTask(), "resolving the download link", cancellationToken);
                ReportPhase(DownloadPhase.Connecting, mirror.Provider);
                var resumed = await DownloadFromMirrorAsync(
                    uri,
                    mirror.Provider,
                    package.Size,
                    partialPath,
                    progress,
                    cancellationToken);

                var actualSize = new FileInfo(partialPath).Length;
                if (actualSize != package.Size)
                {
                    throw new InvalidDataException(
                        $"Size mismatch for '{package.Id}': expected {package.Size}, got {actualSize}.");
                }

                var actualHash = await ArtifactHash.ComputeSha256Async(partialPath, cancellationToken);
                if (resumed && !string.Equals(actualHash, package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    // A resumed prefix may be corrupt or belong to a different
                    // remote revision. Retry this same source once from byte zero.
                    File.Delete(partialPath);
                    resumed = await DownloadFromMirrorAsync(
                        uri, mirror.Provider, package.Size, partialPath, progress, cancellationToken,
                        allowResume: false);
                    if (new FileInfo(partialPath).Length != package.Size)
                        throw new InvalidDataException($"Size mismatch for '{package.Id}' after restarting the download.");
                    actualHash = await ArtifactHash.ComputeSha256Async(partialPath, cancellationToken);
                }
                if (!string.Equals(actualHash, package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"SHA-256 mismatch for '{package.Id}' from '{mirror.Provider}'.");
                }

                File.Move(partialPath, destinationFullPath, true);
                _retryAfter.TryRemove(mirror.Provider, out _);
                return new DownloadResult(destinationFullPath, mirror.Provider, resumed);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                _retryAfter[mirror.Provider] = DateTimeOffset.UtcNow.AddMinutes(1);
                failures.Add(new HttpRequestException($"Mirror '{mirror.Provider}': download timed out.", exception));
                ReportPhase(DownloadPhase.SwitchingMirror, mirror.Provider, DownloadFailure.Timeout);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException
                                               or IOException
                                               or InvalidDataException
                                               or NotSupportedException
                                               or UnauthorizedAccessException
                                               or UriFormatException
                                               or System.Text.Json.JsonException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Loose-file workers share this downloader. Try a healthy provider
                // first for subsequent files, but never remove the failed source:
                // it may still be the only mirror containing a different file.
                _retryAfter[mirror.Provider] = DateTimeOffset.UtcNow.AddMinutes(1);
                failures.Add(new InvalidOperationException(
                    $"Mirror '{mirror.Provider}' failed: {exception.Message}", exception));
                ReportPhase(DownloadPhase.SwitchingMirror, mirror.Provider,
                    exception is GoogleDriveDownloadException { QuotaExceeded: true } ? DownloadFailure.Quota
                    : exception is NetworkIdleException ? DownloadFailure.Timeout : DownloadFailure.Unavailable);

                if (exception is InvalidDataException && File.Exists(partialPath))
                {
                    File.Delete(partialPath);
                }
            }
        }

        throw new AggregateException($"All mirrors failed for package '{package.Id}'.", failures);

        void ReportPhase(DownloadPhase phase, string provider, DownloadFailure failure = DownloadFailure.None) => progress?.Report(new DownloadProgress(
            File.Exists(partialPath) ? Math.Min(new FileInfo(partialPath).Length, package.Size) : 0,
            package.Size, provider) { Phase = phase, Failure = failure });
    }

    // A deadline covers link lookup/headers separately, then each network read.
    // It never limits total transfer duration or times local hashing/disk writes.
    // Keep the application's shared infinite-timeout client (also used by chat).
    private async Task<T> NetworkAsync<T>(Func<CancellationToken, Task<T>> operation, string stage, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_networkIdleTimeout);
        try { return await operation(timeout.Token); }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new NetworkIdleException($"No network progress for {_networkIdleTimeout.TotalSeconds:g} seconds while {stage}; trying another mirror.", error);
        }
    }

    private sealed class NetworkIdleException(string message, Exception inner) : HttpRequestException(message, inner);

    private static bool IsPreferred(string provider, string? preferredProvider) =>
        !string.IsNullOrWhiteSpace(preferredProvider)
        && !string.Equals(preferredProvider, "auto", StringComparison.OrdinalIgnoreCase)
        && string.Equals(provider, preferredProvider, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> DownloadFromMirrorAsync(
        Uri uri,
        string provider,
        long expectedSize,
        string partialPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        bool allowResume = true)
    {
        if (uri.IsFile)
        {
            return await CopyFromLocalFileAsync(
                uri.LocalPath,
                provider,
                expectedSize,
                partialPath,
                progress,
                cancellationToken);
        }

        var existingLength = allowResume && File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        if (existingLength >= expectedSize)
        {
            if (existingLength == expectedSize)
            {
                return true;
            }

            File.Delete(partialPath);
            existingLength = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (existingLength > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existingLength, null);
        }

        using var response = await NetworkAsync(token => GoogleDriveDownloadClient.SendAsync(_httpClient, request, token), "waiting for response/Google confirmation", cancellationToken);
        if (existingLength > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            response.Dispose();
            return await DownloadFromMirrorAsync(
                uri, provider, expectedSize, partialPath, progress, cancellationToken, allowResume: false);
        }
        response.EnsureSuccessStatusCode();

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range is null || range.Unit != "bytes" || range.From != existingLength
                || range.Length != expectedSize || range.To is null || range.To < range.From || range.To >= expectedSize)
            {
                if (existingLength > 0)
                {
                    response.Dispose();
                    return await DownloadFromMirrorAsync(
                        uri, provider, expectedSize, partialPath, progress, cancellationToken, allowResume: false);
                }
                throw new HttpRequestException("Mirror returned an invalid resume range; the existing partial file was preserved.");
            }
        }

        var serverResumed = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (existingLength > 0 && !serverResumed)
        {
            existingLength = 0;
        }

        await using var source = await NetworkAsync(token => response.Content.ReadAsStreamAsync(token), "opening response body", cancellationToken);
        await using var target = new FileStream(
            partialPath,
            serverResumed ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[1024 * 1024];
        var downloaded = existingLength;
        while (true)
        {
            var read = await NetworkAsync(token => source.ReadAsync(buffer.AsMemory(), token).AsTask(), "waiting for file data", cancellationToken);
            if (read == 0)
            {
                break;
            }

            if (read > expectedSize - downloaded)
                throw new InvalidDataException("Mirror returned more data than the signed file size.");

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            downloaded += read;
            progress?.Report(new DownloadProgress(downloaded, expectedSize, provider));
        }

        await target.FlushAsync(cancellationToken);
        return serverResumed;
    }

    private static async Task<bool> CopyFromLocalFileAsync(
        string sourcePath,
        string provider,
        long expectedSize,
        string partialPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sourceFullPath = Path.GetFullPath(sourcePath);
        if (!File.Exists(sourceFullPath))
        {
            throw new FileNotFoundException("Local mirror artifact was not found.", sourceFullPath);
        }

        var sourceLength = new FileInfo(sourceFullPath).Length;
        if (sourceLength != expectedSize)
        {
            throw new InvalidDataException(
                $"Local mirror size mismatch: expected {expectedSize}, got {sourceLength}.");
        }

        var existingLength = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        if (existingLength > sourceLength)
        {
            File.Delete(partialPath);
            existingLength = 0;
        }

        if (existingLength == sourceLength)
        {
            progress?.Report(new DownloadProgress(existingLength, expectedSize, provider));
            return true;
        }

        await using var source = new FileStream(
            sourceFullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        source.Position = existingLength;
        await using var target = new FileStream(
            partialPath,
            existingLength > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[1024 * 1024];
        var copied = existingLength;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            copied += read;
            progress?.Report(new DownloadProgress(copied, expectedSize, provider));
        }

        await target.FlushAsync(cancellationToken);
        return existingLength > 0;
    }
}
