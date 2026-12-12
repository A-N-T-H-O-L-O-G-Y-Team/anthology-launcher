using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Anthology.Update.Core;

/// <summary>
/// Anonymous update downloads under Wine use the bundled curl/LibreSSL rather
/// than Windows Schannel. HTTPS validation stays enabled, with a pinned-package
/// Mozilla CA bundle. Bodies stream directly to the existing updater, not a
/// second on-disk copy. Windows and authenticated application traffic are unchanged.
/// </summary>
public sealed class ProtonHttpsHandler(string executable, string certificateBundle, bool allowRedirects) : HttpMessageHandler
{
    private static readonly string[] ForwardHeaders = ["Accept", "Accept-Language", "User-Agent", "Range", "If-Range", "If-None-Match", "If-Modified-Since", "Cache-Control", "Pragma"];
    public static bool IsWine { get; } = DetectWine();

    private static bool DetectWine()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var module = GetModuleHandle("ntdll.dll");
        return module != IntPtr.Zero && GetProcAddress(module, "wine_get_version") != IntPtr.Zero;
    }

    internal static HttpMessageHandler CreateBundled(bool allowRedirects) => new ProtonHttpsHandler(
        Path.Combine(AppContext.BaseDirectory, "Transport", "curl", "curl.exe"),
        Path.Combine(AppContext.BaseDirectory, "Transport", "curl", "curl-ca-bundle.crt"), allowRedirects);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new HttpRequestException("Missing update address.");
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head || request.Content is not null
            || request.Headers.Authorization is not null || request.Headers.Contains("Cookie"))
            throw new HttpRequestException("The Proton update transport accepts anonymous GET/HEAD only.");
        for (var redirects = 0; ; redirects++)
        {
            RequireHttps(uri);
            var response = await SendOneAsync(request, uri, cancellationToken).ConfigureAwait(false);
            if (!allowRedirects || response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } location)
                return response;
            response.Dispose();
            if (redirects >= 8) throw new HttpRequestException("Too many HTTPS update redirects.");
            uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            // Never downgrade, forward credentials, or accept a local file redirect.
        }
    }

    private static void RequireHttps(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
            throw new HttpRequestException("Update transport requires HTTPS without URL credentials.");
    }

    private async Task<HttpResponseMessage> SendOneAsync(HttpRequestMessage original, Uri uri, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(executable) || !File.Exists(certificateBundle))
            throw new FileNotFoundException("Не найден защищённый сетевой модуль PortProton. Установите полный патч лаунчера.");
        var start = new ProcessStartInfo(Path.GetFullPath(executable))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
        };
        // --disable MUST be first: never read .curlrc, including insecure/proxy overrides.
        foreach (var arg in new[] { "--disable", "--silent", "--show-error", "--globoff", "--no-buffer", "--http1.1",
            "--include", "--suppress-connect-headers", "--proto", "=https", "--proto-redir", "=https",
            "--connect-timeout", "30", "--speed-time", "45", "--speed-limit", "1", "--cacert", Path.GetFullPath(certificateBundle),
            "--proxy-cacert", Path.GetFullPath(certificateBundle), "--config", "-" }) start.ArgumentList.Add(arg);
        if (original.Method == HttpMethod.Head) start.ArgumentList.Add("--head");
        start.Environment.Remove("CURL_CA_BUNDLE"); start.Environment.Remove("SSL_CERT_FILE"); start.Environment.Remove("SSL_CERT_DIR");
        var process = new Process { StartInfo = start };
        if (!process.Start()) { process.Dispose(); throw new HttpRequestException("Cannot start Proton HTTPS transport."); }
        var body = new CurlBody(process);
        using var cancellation = token.Register(body.Abort);
        try
        {
            await process.StandardInput.WriteLineAsync("url = " + Quote(uri.AbsoluteUri)).ConfigureAwait(false);
            foreach (var name in ForwardHeaders)
                if (original.Headers.TryGetValues(name, out var values))
                    foreach (var value in values)
                        await process.StandardInput.WriteLineAsync("header = " + Quote(name + ": " + value)).ConfigureAwait(false);
            process.StandardInput.Close();
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            headerTimeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var headerCancellation = headerTimeout.Token.Register(body.Abort);
            for (var interim = 0; interim < 8; interim++)
            {
                var headers = await ReadHeadersAsync(body, headerTimeout.Token).ConfigureAwait(false);
                var lines = headers.Split("\r\n", StringSplitOptions.None);
                var status = lines[0].Split(' ', 3);
                if (status.Length < 2 || !status[0].StartsWith("HTTP/1.", StringComparison.Ordinal)
                    || !int.TryParse(status[1], out var code) || code is < 100 or > 599)
                    throw new HttpRequestException("Invalid Proton HTTPS response.");
                if (code < 200) continue;
                var response = new HttpResponseMessage((HttpStatusCode)code)
                {
                    RequestMessage = new HttpRequestMessage(original.Method, uri),
                    Content = new StreamContent(body), Version = HttpVersion.Version11,
                };
                try
                {
                    foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
                    {
                        var split = line.IndexOf(':');
                        if (split <= 0) throw new HttpRequestException("Invalid Proton HTTPS response header.");
                        var name = line[..split]; var value = line[(split + 1)..].Trim();
                        // curl has already decoded HTTP transfer framing (not content encoding).
                        if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!response.Headers.TryAddWithoutValidation(name, value)) response.Content.Headers.TryAddWithoutValidation(name, value);
                    }
                    return response;
                }
                catch { response.Dispose(); throw; }
            }
            throw new HttpRequestException("Too many interim HTTPS responses.");
        }
        catch (Exception error)
        {
            body.Dispose();
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            if (error is IOException or System.ComponentModel.Win32Exception)
                throw new HttpRequestException("Proton HTTPS transport failed before receiving a response.", error);
            throw;
        }
    }

    private static string Quote(string value)
    {
        if (value.Any(char.IsControl)) throw new HttpRequestException("Control characters in update request.");
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static async Task<string> ReadHeadersAsync(Stream stream, CancellationToken token)
    {
        using var data = new MemoryStream(); var one = new byte[1]; var end = 0;
        while (data.Length < 64 * 1024)
        {
            if (await stream.ReadAsync(one, token).ConfigureAwait(false) == 0) throw new HttpRequestException("Empty HTTPS response.");
            data.WriteByte(one[0]);
            end = (end << 8) | one[0];
            if (end == 0x0d0a0d0a) return Encoding.ASCII.GetString(data.ToArray());
        }
        throw new HttpRequestException("HTTPS headers exceed the safety limit.");
    }

    private sealed class CurlBody : Stream
    {
        private readonly Process process;
        private readonly Stream output;
        private readonly Task stderr;
        private int disposed;
        public CurlBody(Process process)
        {
            this.process = process; output = new BufferedStream(process.StandardOutput.BaseStream, 16384);
            stderr = DrainErrors(process.StandardError);
        }
        // Drain stderr without retaining URLs, proxy credentials or unlimited text.
        private static async Task DrainErrors(StreamReader reader)
        { var chars = new char[512]; try { while (await reader.ReadAsync(chars).ConfigureAwait(false) != 0) { } } catch (IOException) { } catch (ObjectDisposedException) { } }
        public void Abort() { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            cancellationToken.ThrowIfCancellationRequested();
            using var cancel = cancellationToken.Register(Abort);
            try
            {
                var count = await output.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); await stderr.ConfigureAwait(false);
                    if (process.ExitCode != 0) throw new HttpRequestException($"Proton HTTPS transport failed (curl {process.ExitCode}). Certificate verification remains enabled.");
                }
                return count;
            }
            catch when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        protected override void Dispose(bool disposing)
        { if (disposing && Interlocked.Exchange(ref disposed, 1) == 0) { Abort(); output.Dispose(); process.Dispose(); } base.Dispose(disposing); }
        public override bool CanRead => disposed == 0;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
