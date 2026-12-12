using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anthology.Update.Core;

/// <summary>Revalidate a signed manifest without transferring an unchanged body.
/// An ETag is an opaque server validator, not a replacement for a signature.</summary>
public static class ConditionalManifestCache
{
    private const int Limit = 128 * 1024 * 1024;
    private sealed record Metadata(string Source, string Hash, string? ETag, DateTimeOffset? Modified);

    public static async Task<byte[]> GetAsync(HttpClient client, string source, string stateRoot,
        Func<CancellationToken, Task<Uri>> resolve, Action<byte[]> validate,
        CancellationToken token = default, IProgress<UpdateProgress>? progress = null)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        var directory = Path.Combine(stateRoot, "ManifestCache");
        var bodyPath = Path.Combine(directory, id + ".json");
        var metaPath = Path.Combine(directory, id + ".meta");
        Metadata? metadata = null;
        byte[]? cached = null;
        try
        {
            if (File.Exists(metaPath) && File.Exists(bodyPath) && new FileInfo(metaPath).Length <= 16384
                && new FileInfo(bodyPath).Length <= Limit)
            {
                metadata = JsonSerializer.Deserialize<Metadata>(await File.ReadAllTextAsync(metaPath, token));
                cached = await File.ReadAllBytesAsync(bodyPath, token);
                if (metadata?.Source != source || metadata.Hash != Convert.ToHexString(SHA256.HashData(cached)))
                    throw new InvalidDataException("Manifest cache mismatch.");
                validate(cached); // Check the current trust key and channel even on HTTP 304.
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException)
        { metadata = null; cached = null; }

        var uri = await resolve(token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            // Revalidate CDN caches instead of forcing a new cache key on every poll.
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            if (cached is not null && metadata is not null && attempt == 0)
            {
                if (EntityTagHeaderValue.TryParse(metadata.ETag, out var tag))
                    request.Headers.IfNoneMatch.Add(tag);
                else if (metadata.Modified is not null)
                    request.Headers.IfModifiedSince = metadata.Modified;
            }
            using var response = await GoogleDriveDownloadClient.SendAsync(client, request, token);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                if (cached is not null && (request.Headers.IfNoneMatch.Count > 0 || request.Headers.IfModifiedSince is not null))
                {
                    progress?.Report(new UpdateProgress(UpdateStage.Checking, "Манифест не изменился — используем проверенную копию") { CheckPhase = "manifest" });
                    return cached;
                }
                // A malformed 304 without a validator must never mean "no update".
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > Limit) throw new InvalidDataException("Manifest exceeds the 128 MiB safety limit.");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var output = new MemoryStream();
            var block = new byte[65536];
            int read;
            while ((read = await input.ReadAsync(block, token)) > 0)
            {
                if (output.Length + read > Limit) throw new InvalidDataException("Manifest exceeds the 128 MiB safety limit.");
                output.Write(block, 0, read);
                progress?.Report(new UpdateProgress(UpdateStage.Checking, "Получение изменённого манифеста",
                    DownloadedBytes: output.Length, TotalBytes: response.Content.Headers.ContentLength ?? 0) { CheckPhase = "manifest" });
            }
            var bytes = output.ToArray();
            validate(bytes); // Never persist an invalid download as the new cache baseline.
            var next = new Metadata(source, Convert.ToHexString(SHA256.HashData(bytes)),
                response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
            try
            {
                Directory.CreateDirectory(directory);
                await AtomicWrite(bodyPath, bytes, token);
                await AtomicWrite(metaPath, JsonSerializer.SerializeToUtf8Bytes(next), token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* Read-only cache must not prevent a verified update check. */ }
            return bytes;
        }
        throw new HttpRequestException("Server returned 304 without a usable verified manifest.");
    }

    private static async Task AtomicWrite(string path, byte[] bytes, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllBytesAsync(temporary, bytes, token); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
