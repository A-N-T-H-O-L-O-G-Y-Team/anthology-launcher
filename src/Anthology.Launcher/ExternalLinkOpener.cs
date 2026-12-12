using System.Diagnostics;

namespace Anthology.Desktop;

/// <summary>Immediate first activation; coalesce only repeated opens of the same URL.</summary>
public sealed class ExternalLinkOpener(Action<Uri> launch, TimeProvider? clock = null)
{
    public static ExternalLinkOpener Shared { get; } = new(uri =>
    {
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    });

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, long> _recent = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(1);

    public bool TryOpen(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("Укажите корректную ссылку HTTP или HTTPS без учётных данных.", nameof(value));
        lock (_sync)
        {
            var now = _clock.GetTimestamp();
            foreach (var key in _recent.Where(item => _clock.GetElapsedTime(item.Value, now) >= RepeatInterval)
                         .Select(item => item.Key).ToArray())
                _recent.Remove(key);
            if (_recent.ContainsKey(uri.AbsoluteUri)) return false;
            // Bounded memory even if many unrelated links are opened programmatically.
            if (_recent.Count >= 64) _recent.Remove(_recent.MinBy(item => item.Value).Key);
            _recent[uri.AbsoluteUri] = now;
            try { launch(uri); }
            catch
            {
                _recent.Remove(uri.AbsoluteUri); // A failed browser start must be retryable immediately.
                throw;
            }
            return true;
        }
    }
}
