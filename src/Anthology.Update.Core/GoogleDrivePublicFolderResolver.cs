using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Anthology.Contracts;

namespace Anthology.Update.Core;

/// <summary>Anonymous, read-only path lookup in an owner-shared Drive folder.
/// No API key, OAuth, browser cookies, script execution or private Drive API.</summary>
public sealed partial class GoogleDrivePublicFolderResolver(HttpClient httpClient) : IMirrorResolver
{
    private const int MaximumPageBytes = 8 * 1024 * 1024;
    private static readonly ConditionalWeakTable<HttpClient, FolderCache> Caches = new();
    public bool CanResolve(MirrorManifest mirror) => IsPublicFolderUrl(mirror.Url);

    public static bool IsPublicFolderUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort
        && uri.Host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
        && FolderPath().IsMatch(uri.AbsolutePath);

    public async ValueTask<Uri> ResolveAsync(MirrorManifest mirror, CancellationToken cancellationToken) =>
        await ResolveDownloadAsync(httpClient, mirror.Url, cancellationToken);

    public static async Task<Uri> ResolveDownloadAsync(HttpClient client, string source, CancellationToken cancellationToken = default)
    {
        if (!IsPublicFolderUrl(source)) throw new InvalidDataException("Google Drive: expected a public folder URL.");
        var uri = new Uri(source);
        var id = FolderPath().Match(uri.AbsolutePath).Groups[1].Value;
        var path = Query(uri, "path");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Google Drive: the folder link needs a file path.");
        // Accept the leading slash used by Yandex-style templates, but never a
        // traversal, drive-qualified path or encoded slash inside a filename.
        var normalized = PathSafety.NormalizeRelativePath(path.Replace('\\', '/').TrimStart('/'));
        var segments = normalized.Split('/');
        if (segments.Length > 64) throw new InvalidDataException("Google Drive: file path is too deep.");
        var resourceKey = Query(uri, "resourcekey");
        if (resourceKey is not null && !Identifier().IsMatch(resourceKey)) throw new InvalidDataException("Google Drive: invalid resource key.");
        var visited = new HashSet<string>(StringComparer.Ordinal) { id };
        for (var index = 0; index < segments.Length; index++)
        {
            var entries = await ReadFolderAsync(client, id, resourceKey, cancellationToken);
            var matches = entries.Where(entry => entry.Name.Equals(segments[index], StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
                throw new FileNotFoundException($"Google Drive: файл или папка ещё не синхронизированы либо недоступны по ссылке: {normalized}");
            if (matches.Length != 1)
                throw new InvalidDataException($"Google Drive: несколько файлов с одинаковым именем: {segments[index]}");
            var match = matches[0];
            if (index == segments.Length - 1)
            {
                if (match.IsFolder) throw new InvalidDataException("Google Drive: expected a file, found a folder.");
                return WebShareMirrorResolver.ResolveShareUrl(match.Url);
            }
            if (!match.IsFolder || !visited.Add(match.Id)) throw new InvalidDataException("Google Drive: invalid or cyclic folder path.");
            id = match.Id;
            resourceKey = Query(new Uri(match.Url), "resourcekey");
        }
        throw new InvalidDataException("Google Drive: file path is empty.");
    }

    public static async Task<IReadOnlyList<GooglePublicFolderEntry>> ReadFolderAsync(
        HttpClient client, string id, string? resourceKey = null, CancellationToken cancellationToken = default)
    {
        if (!Identifier().IsMatch(id) || resourceKey is not null && !Identifier().IsMatch(resourceKey))
            throw new InvalidDataException("Google Drive: invalid folder identifier.");
        if (client.DefaultRequestHeaders.Authorization is not null)
            throw new InvalidOperationException("Public Google Drive lookup must not send Authorization.");
        var cache = Caches.GetValue(client, _ => new FolderCache());
        var cacheKey = id + "/" + resourceKey;
        cancellationToken.ThrowIfCancellationRequested();
        if (cache.TryRead(cacheKey, out var fromCache))
            return fromCache;

        var hash = StringComparer.Ordinal.GetHashCode(cacheKey) & int.MaxValue;
        var gate = cache.LookupGates[hash % cache.LookupGates.Length];
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryRead(cacheKey, out fromCache))
                return fromCache;
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://drive.google.com/embeddedfolderview?id=" + id
                + (resourceKey is null ? "" : "&resourcekey=" + Uri.EscapeDataString(resourceKey)));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } finalUri
                && (finalUri.Scheme != "https" || finalUri.Host != "drive.google.com" || finalUri.AbsolutePath != "/embeddedfolderview"))
                throw new InvalidDataException("Google Drive: public folder lookup redirected to a non-folder page.");
            if (response.Content.Headers.ContentLength > MaximumPageBytes)
                throw new InvalidDataException("Google Drive: folder listing is too large.");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var bytes = new byte[32768];
            int count;
            while ((count = await input.ReadAsync(bytes, cancellationToken)) != 0)
            {
                if (buffer.Length + count > MaximumPageBytes) throw new InvalidDataException("Google Drive: folder listing is too large.");
                buffer.Write(bytes, 0, count);
            }
            IReadOnlyList<GooglePublicFolderEntry> entries;
            try { entries = ParseFolderHtml(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length)); }
            catch (RegexMatchTimeoutException error) { throw new InvalidDataException("Google Drive: unsupported folder page format.", error); }
            cache.Store(cacheKey, entries);
            return entries;
        }
        finally { gate.Release(); }
    }

    public static IReadOnlyList<GooglePublicFolderEntry> ParseFolderHtml(string html)
    {
        if (html.Length > MaximumPageBytes || !html.Contains("class=\"flip-entries\"", StringComparison.Ordinal)
            || !html.Contains("</html>", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Google Drive: public folder page is unavailable or its format has changed.");
        var result = new List<GooglePublicFolderEntry>();
        var entryCount = EntryMarker().Count(html);
        foreach (Match anchor in EntryAnchor().Matches(html))
        {
            var url = WebUtility.HtmlDecode(anchor.Groups["url"].Value);
            var name = WebUtility.HtmlDecode(anchor.Groups["name"].Value);
            if (name.Contains('<') || name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl)
                || name is "." or ".." || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("Google Drive: unsafe public entry name.");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "drive.google.com"
                || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
                throw new InvalidDataException("Google Drive: unsupported public entry link.");
            var folderMatch = FolderPath().Match(uri.AbsolutePath);
            var fileMatch = FilePath().Match(uri.AbsolutePath);
            if (!folderMatch.Success && !fileMatch.Success)
                throw new InvalidDataException("Google Drive: only ordinary files and folders are supported.");
            var key = Query(uri, "resourcekey");
            if (key is not null && !Identifier().IsMatch(key)) throw new InvalidDataException("Google Drive: invalid entry resource key.");
            result.Add(new GooglePublicFolderEntry((folderMatch.Success ? folderMatch : fileMatch).Groups[1].Value,
                name, folderMatch.Success, url));
        }
        if (result.Count != entryCount || result.Count > 20000)
            throw new InvalidDataException("Google Drive: incomplete or unsupported public folder listing.");
        return result;
    }

    private static string? Query(Uri uri, string key)
    {
        var values = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2)).Where(pair => pair.Length == 2 && pair[0].Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (values.Length > 1) throw new InvalidDataException("Google Drive: duplicate link parameter.");
        return values.Length == 0 ? null : Uri.UnescapeDataString(values[0][1]);
    }

    [GeneratedRegex(@"\A/drive/folders/([A-Za-z0-9_-]{6,256})/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FolderPath();
    [GeneratedRegex(@"\A/file/d/([A-Za-z0-9_-]{6,256})/view/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FilePath();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{6,256}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
    [GeneratedRegex("class=\"flip-entry\"", RegexOptions.CultureInvariant)]
    private static partial Regex EntryMarker();
    [GeneratedRegex("<a\\b[^>]*href=\"(?<url>[^\"]+)\"[^>]*>(?:(?!</a>).)*?<div class=\"flip-entry-title\">(?<name>[^<]*)</div>(?:(?!</a>).)*?</a>", RegexOptions.Singleline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex EntryAnchor();

    private sealed class FolderCache
    {
        // A folder always uses the same gate. Other folders can be fetched in
        // parallel, with a ceiling of four concurrent listing requests.
        public SemaphoreSlim[] LookupGates { get; } = [new(1, 1), new(1, 1), new(1, 1), new(1, 1)];
        private readonly ConcurrentDictionary<string, CachedFolder> _entries = new(StringComparer.Ordinal);
        private readonly object _storeLock = new();

        public bool TryRead(string key, out IReadOnlyList<GooglePublicFolderEntry> entries)
        {
            if (_entries.TryGetValue(key, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
            {
                entries = cached.Entries;
                return true;
            }
            entries = [];
            return false;
        }

        public void Store(string key, IReadOnlyList<GooglePublicFolderEntry> entries)
        {
            lock (_storeLock)
            {
                if (_entries.Count >= 128 && !_entries.ContainsKey(key))
                {
                    // Keep other cached folders warm when evicting one entry.
                    var oldest = _entries.MinBy(item => item.Value.Expires);
                    _entries.TryRemove(oldest.Key, out _);
                }
                _entries[key] = new CachedFolder(DateTimeOffset.UtcNow.AddSeconds(15), entries);
            }
        }
    }
    private sealed record CachedFolder(DateTimeOffset Expires, IReadOnlyList<GooglePublicFolderEntry> Entries);
}

public sealed record GooglePublicFolderEntry(string Id, string Name, bool IsFolder, string Url);
