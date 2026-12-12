using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Anthology.Launcher;

public sealed class LinuxSessionGuard(string secret)
{
    public string Origin { get; set; } = "";
    private const string Cookie = "anthology-local-session";
    private readonly byte[] _secret = Encoding.UTF8.GetBytes(secret);

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var remote = context.Connection.RemoteIpAddress;
        var expectedHost = Uri.TryCreate(Origin, UriKind.Absolute, out var origin) ? origin.Authority : "";
        // No DNS hostnames, cross-site forms, WebSocket handshakes or LAN connections can reach local file operations.
        if (remote is null || !IPAddress.IsLoopback(remote) || expectedHost.Length == 0
            || request.Host.Value != expectedHost || !HttpMethods.IsGet(request.Method) && !HttpMethods.IsPost(request.Method)
            || request.Headers.Origin.Count > 0 && request.Headers.Origin.ToString() != Origin
            || request.Headers["Sec-Fetch-Site"].ToString() == "cross-site")
        { context.Response.StatusCode = 403; return; }
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        context.Response.Headers["Cache-Control"] = "no-store";
        if (request.Path == "/_session" && HttpMethods.IsGet(request.Method) && EqualsSecret(request.Query["key"].ToString()))
        {
            context.Response.Cookies.Append(Cookie, secret, new CookieOptions
            { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
            context.Response.Redirect("/"); return;
        }
        if (!EqualsSecret(request.Cookies[Cookie])) { context.Response.StatusCode = 403; return; }
        await next(context);
    }

    private bool EqualsSecret(string? value) => value is not null && value.Length == secret.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), _secret);
}
