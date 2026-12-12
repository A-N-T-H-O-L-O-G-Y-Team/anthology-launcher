using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Anthology.Update.Core;

/// <summary>A terminal Google web-download failure. Another mirror may still be used.</summary>
public sealed class GoogleDriveDownloadException(string message) : HttpRequestException(message)
{
    public bool QuotaExceeded { get; init; }
}

/// <summary>
/// Opens anonymous Google blob downloads, including one bounded download-confirmation
/// form. It never submits login forms, executes scripts or follows arbitrary form actions.
/// Callers retain their signed size/hash checks and own the returned response.
/// </summary>
public static partial class GoogleDriveDownloadClient
{
    private const int MaximumHtmlBytes = 256 * 1024;
    private const int MaximumRedirects = 8;
    private static readonly HashSet<string> AllowedFields = new(StringComparer.Ordinal)
        { "id", "export", "confirm", "uuid", "at", "resourcekey" };
    private static readonly string[] ForwardedHeaders = ["Range", "If-Range", "If-None-Match", "If-Modified-Since", "Accept", "Cache-Control", "Pragma"];

    public static bool IsGoogleDriveUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsGoogleDriveHost(uri.Host);

    /// <summary>
    /// Production transport: Google redirects must be inspected here before a
    /// followup is sent. Other providers retain normal HTTP redirect handling.
    /// Injected test clients can supply their own redirect-disabled handlers.
    /// </summary>
    public static HttpMessageHandler CreateHttpMessageHandler() => new DownloadRoutingHandler();

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        var originalUri = request.RequestUri ?? throw new ArgumentException("Download request needs a URI.", nameof(request));
        if (!IsGoogleDriveHost(originalUri.Host))
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        RequireHttps(originalUri);
        var fileId = WebShareMirrorResolver.GetGoogleDriveFileId(originalUri)
            ?? throw Failure("Google Drive download link does not identify a file.");
        if (request.Method != HttpMethod.Get || request.Headers.Authorization is not null
            || client.DefaultRequestHeaders.Authorization is not null)
            throw Failure("Google Drive public downloads require an anonymous GET request.");
        var resourceKey = WebShareMirrorResolver.GetGoogleDriveResourceKey(originalUri);

        var response = await SendFollowingTrustedRedirectsAsync(client, request, fileId, resourceKey, cancellationToken);
        try
        {
            if (!IsInterstitial(response))
                return response;

            var html = await ReadHtmlAsync(response, cancellationToken);
            var responseUri = response.RequestMessage?.RequestUri ?? originalUri;
            Uri confirmationUri;
            try { confirmationUri = ParseConfirmation(html, responseUri, fileId, resourceKey); }
            catch (RegexMatchTimeoutException) { throw Failure("Google Drive returned an unsupported confirmation page."); }
            response.Dispose();
            using var confirmation = CreateFollowup(request, confirmationUri);
            response = await SendFollowingTrustedRedirectsAsync(client, confirmation, fileId, resourceKey, cancellationToken);
            if (IsInterstitial(response))
                throw Failure("Google Drive did not return the file after confirmation; another mirror is required.");
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async Task<HttpResponseMessage> SendFollowingTrustedRedirectsAsync(
        HttpClient client, HttpRequestMessage request, string fileId, string? resourceKey, CancellationToken cancellationToken)
    {
        var current = request;
        HttpRequestMessage? ownedRequest = null;
        try
        {
            for (var redirects = 0; redirects <= MaximumRedirects; redirects++)
            {
                var response = await client.SendAsync(current, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                try
                {
                    var finalUri = response.RequestMessage?.RequestUri ?? current.RequestUri!;
                    RequireDownloadHost(finalUri);
                    RequireDownloadIdentity(finalUri, fileId, resourceKey);
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                        throw Failure($"Google Drive refused anonymous download (HTTP {(int)response.StatusCode}); another mirror is required.");
                    if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                        return response;
                    if (redirects == MaximumRedirects || response.Headers.Location is not { } location)
                        throw Failure("Google Drive returned too many or invalid download redirects.");
                    var target = new Uri(finalUri, location);
                    RequireDownloadHost(target);
                    RequireDownloadIdentity(target, fileId, resourceKey);
                    if (resourceKey is not null && IsGoogleDriveHost(target.Host)
                        && WebShareMirrorResolver.GetGoogleDriveResourceKey(target) is null)
                    {
                        var builder = new UriBuilder(target);
                        var query = builder.Query.TrimStart('?');
                        builder.Query = (query.Length == 0 ? string.Empty : query + "&")
                            + "resourcekey=" + Uri.EscapeDataString(resourceKey);
                        target = builder.Uri;
                    }
                    ownedRequest?.Dispose();
                    ownedRequest = CreateFollowup(request, target);
                    current = ownedRequest;
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
                response.Dispose();
            }
            throw Failure("Google Drive returned too many download redirects.");
        }
        finally
        {
            ownedRequest?.Dispose();
        }
    }

    private static HttpRequestMessage CreateFollowup(HttpRequestMessage original, Uri target)
    {
        // Reapply only download/cache headers. Never forward Authorization or an
        // arbitrary caller header to a form action or a redirected download host.
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        foreach (var name in ForwardedHeaders)
            if (original.Headers.TryGetValues(name, out var values))
                request.Headers.TryAddWithoutValidation(name, values);
        return request;
    }

    private static bool IsInterstitial(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            return false;
        // A real, signed loose .html file can legitimately be downloaded as an
        // attachment. Google warning/login/quota pages are displayed inline.
        if (string.Equals(response.Content.Headers.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase))
            return false;
        var type = response.Content.Headers.ContentType?.MediaType;
        return string.Equals(type, "text/html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ReadHtmlAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaximumHtmlBytes)
            throw Failure("Google Drive returned an oversized confirmation page.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        while (true)
        {
            var read = await source.ReadAsync(block.AsMemory(0, Math.Min(block.Length, MaximumHtmlBytes + 1 - (int)buffer.Length)), cancellationToken);
            if (read == 0)
                break;
            buffer.Write(block, 0, read);
            if (buffer.Length > MaximumHtmlBytes)
                throw Failure("Google Drive returned an oversized confirmation page.");
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static Uri ParseConfirmation(string html, Uri responseUri, string expectedId, string? originalResourceKey)
    {
        if (html.Contains("Google Drive - Quota exceeded", StringComparison.OrdinalIgnoreCase)
            || html.Contains("Download quota exceeded", StringComparison.OrdinalIgnoreCase)
            || html.Contains("Too many users have viewed or downloaded this file recently", StringComparison.OrdinalIgnoreCase))
            throw new GoogleDriveDownloadException("Google Drive download quota exceeded; another mirror is required.") { QuotaExceeded = true };
        Uri? confirmation = null;
        foreach (Match form in FormPattern().Matches(html))
        {
            var attributes = ParseAttributes(form.Groups["attributes"].Value);
            if (!attributes.TryGetValue("id", out var formId) || formId != "download-form")
                continue;
            if (confirmation is not null || !attributes.TryGetValue("action", out var action)
                || (attributes.TryGetValue("method", out var method) && !method.Equals("get", StringComparison.OrdinalIgnoreCase)))
                throw Failure("Google Drive returned an invalid download confirmation form.");
            var target = RequireFormAction(responseUri, action);
            var fields = ParseQuery(target.Query);
            var inputs = InputPattern().Matches(form.Groups["body"].Value);
            if (inputs.Count > 16)
                throw Failure("Google Drive returned an invalid download confirmation form.");
            foreach (Match input in inputs)
            {
                var values = ParseAttributes(input.Groups["attributes"].Value);
                if (!values.TryGetValue("name", out var name))
                    continue;
                if (!values.TryGetValue("type", out var type) || !type.Equals("hidden", StringComparison.OrdinalIgnoreCase)
                    || !values.TryGetValue("value", out var value) || !fields.TryAdd(name, value))
                    throw Failure("Google Drive returned an invalid download confirmation field.");
            }
            confirmation = BuildConfirmation(target, fields, expectedId, originalResourceKey);
        }
        if (confirmation is not null)
            return confirmation;

        // Older Google pages expose a specifically identified download link.
        foreach (Match anchor in AnchorPattern().Matches(html))
        {
            var attributes = ParseAttributes(anchor.Groups["attributes"].Value);
            if (!attributes.TryGetValue("id", out var id) || id != "uc-download-link")
                continue;
            if (confirmation is not null || !attributes.TryGetValue("href", out var href))
                throw Failure("Google Drive returned an invalid download confirmation link.");
            var target = RequireFormAction(responseUri, href);
            confirmation = BuildConfirmation(target, ParseQuery(target.Query), expectedId, originalResourceKey);
        }
        return confirmation ?? throw Failure("Google Drive returned a login, quota or unsupported download page; another mirror is required.");
    }

    private static Uri BuildConfirmation(Uri target, Dictionary<string, string> fields, string expectedId, string? originalResourceKey)
    {
        if (fields.Any(pair => !AllowedFields.Contains(pair.Key) || pair.Value.Length > 8192 || pair.Value.Any(char.IsControl))
            || !fields.TryGetValue("id", out var id) || id != expectedId
            || !fields.TryGetValue("confirm", out var confirm) || string.IsNullOrWhiteSpace(confirm)
            || (fields.TryGetValue("export", out var export) && export != "download"))
            throw Failure("Google Drive confirmation does not match the requested file.");
        fields["export"] = "download";
        if (originalResourceKey is not null)
        {
            if (fields.TryGetValue("resourcekey", out var resourceKey) && resourceKey != originalResourceKey)
                throw Failure("Google Drive confirmation changed the resource key.");
            fields["resourcekey"] = originalResourceKey;
        }
        var builder = new UriBuilder(target)
        {
            Query = string.Join('&', fields.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))),
        };
        if (builder.Uri.AbsoluteUri.Length > 16 * 1024)
            throw Failure("Google Drive confirmation link is too long.");
        return builder.Uri;
    }

    private static Dictionary<string, string> ParseAttributes(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributePattern().Matches(text))
        {
            var value = match.Groups["double"].Success ? match.Groups["double"].Value
                : match.Groups["single"].Success ? match.Groups["single"].Value : match.Groups["plain"].Value;
            if (!result.TryAdd(match.Groups["name"].Value, WebUtility.HtmlDecode(value)))
                throw Failure("Google Drive returned ambiguous confirmation attributes.");
        }
        return result;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !fields.TryAdd(Uri.UnescapeDataString(pair[0]), Uri.UnescapeDataString(pair[1])))
                throw Failure("Google Drive returned an ambiguous confirmation query.");
        }
        return fields;
    }

    private static Uri RequireFormAction(Uri responseUri, string action)
    {
        if (!Uri.TryCreate(responseUri, action, out var uri))
            throw Failure("Google Drive returned an invalid confirmation address.");
        RequireHttps(uri);
        if (!string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == "/download"
                || uri.Host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == "/uc"))
            throw Failure("Google Drive returned an untrusted confirmation address.");
        return uri;
    }

    private static bool IsGoogleDriveHost(string host) =>
        host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase);

    private static void RequireDownloadHost(Uri uri)
    {
        RequireHttps(uri);
        if (!IsGoogleDriveHost(uri.Host) && !uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            throw Failure("Google Drive redirected the download to an unsupported host.");
    }

    private static void RequireDownloadIdentity(Uri uri, string expectedId, string? originalResourceKey)
    {
        var id = WebShareMirrorResolver.GetGoogleDriveFileId(uri);
        if (id is not null && id != expectedId)
            throw Failure("Google Drive redirected the download to a different file.");
        var resourceKey = WebShareMirrorResolver.GetGoogleDriveResourceKey(uri);
        if (originalResourceKey is not null && resourceKey is not null && resourceKey != originalResourceKey)
            throw Failure("Google Drive redirected the download with a different resource key.");
    }

    private static void RequireHttps(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || uri.UserInfo.Length != 0)
            throw Failure("Google Drive download addresses must use trusted HTTPS endpoints.");
    }

    private static GoogleDriveDownloadException Failure(string message) => new(message);

    private sealed class DownloadRoutingHandler : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _google = new(new HttpClientHandler { AllowAutoRedirect = false });
        private readonly HttpMessageInvoker _other = new(new HttpClientHandler());
        private readonly HttpMessageInvoker? _protonGoogle = ProtonHttpsHandler.IsWine ? new(ProtonHttpsHandler.CreateBundled(false)) : null;
        private readonly HttpMessageInvoker? _protonOther = ProtonHttpsHandler.IsWine ? new(ProtonHttpsHandler.CreateBundled(true)) : null;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri?.Host ?? string.Empty;
            if (_protonOther is not null && request.RequestUri?.Scheme == "https"
                && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head) && request.Content is null
                && request.Headers.Authorization is null && !request.Headers.Contains("Cookie"))
                return (IsGoogleDriveHost(host) || host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
                    ? _protonGoogle! : _protonOther).SendAsync(request, cancellationToken);
            var transport = IsGoogleDriveHost(host) || host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
                ? _google : _other;
            return transport.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _google.Dispose();
                _other.Dispose();
                _protonGoogle?.Dispose();
                _protonOther?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [GeneratedRegex("<form\\b(?<attributes>(?:\"[^\"]*\"|'[^']*'|[^'\">])*)>(?<body>.*?)</form\\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
    private static partial Regex FormPattern();
    [GeneratedRegex("<input\\b(?<attributes>(?:\"[^\"]*\"|'[^']*'|[^'\">])*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
    private static partial Regex InputPattern();
    [GeneratedRegex("<a\\b(?<attributes>(?:\"[^\"]*\"|'[^']*'|[^'\">])*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
    private static partial Regex AnchorPattern();
    [GeneratedRegex("(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\\s*=\\s*(?:\"(?<double>[^\"]*)\"|'(?<single>[^']*)'|(?<plain>[^\\s\"'=<>`]+))", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
    private static partial Regex AttributePattern();
}
