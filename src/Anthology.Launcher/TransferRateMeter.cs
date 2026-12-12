namespace Anthology.Launcher;

// Sliding-window rate from aggregate byte counters, independent of event count
// and render frequency. Initial cached/resumed bytes are a baseline, not traffic.
internal sealed class TransferRateMeter(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private string? _transfer;
    private long _lastBytes;
    private long _lastChange;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    public void Reset()
    {
        _samples.Clear();
        _transfer = null;
        _lastBytes = 0;
    }

    public void Report(string transfer, long bytes)
    {
        var now = _time.GetTimestamp();
        if (_transfer != transfer || bytes < _lastBytes)
        {
            Reset();
            _transfer = transfer;
        }
        if (_samples.Count == 0 || bytes != _lastBytes)
        {
            _samples.Enqueue((now, bytes));
            _lastChange = now;
            _lastBytes = bytes;
        }
        Trim(now);
    }

    public long BytesPerSecond
    {
        get
        {
            var now = _time.GetTimestamp();
            Trim(now);
            if (_samples.Count < 2 || _time.GetElapsedTime(_lastChange, now) >= Window) return 0;
            var first = _samples.Peek();
            var seconds = _time.GetElapsedTime(first.Time, now).TotalSeconds;
            return seconds < 0.1 ? 0 : (long)Math.Max(0, (_lastBytes - first.Bytes) / seconds);
        }
    }

    private void Trim(long now)
    {
        // Keep one baseline just before the window; the queue is bounded by the
        // UI sampling rate, not the number of network reads.
        while (_samples.Count > 2 && _time.GetElapsedTime(_samples.ElementAt(1).Time, now) >= Window)
            _samples.Dequeue();
    }
}
