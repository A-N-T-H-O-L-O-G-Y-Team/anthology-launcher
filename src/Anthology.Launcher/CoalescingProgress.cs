namespace Anthology.Launcher;

/// <summary>
/// Keeps only the latest progress, with at most one outstanding dispatcher call.
/// A busy UI receives the current value when it executes that call, not a queued
/// history of network reads. Disposing drains the final state before returning.
/// </summary>
internal sealed class CoalescingProgress<T> : IProgress<T>, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Func<Action, Task> _dispatch;
    private readonly Action<T> _apply;
    private readonly CancellationToken _lifetime;
    private readonly CancellationTokenSource _stop;
    private readonly Task _pump;
    private readonly TimeSpan _interval;
    private readonly bool _heartbeat;
    private bool _hasValue;
    private T? _latest;
    private bool _pending;
    private bool _accepting = true;

    public CoalescingProgress(Func<Action, Task> dispatch, Action<T> apply,
        TimeSpan? interval = null, bool heartbeat = false, CancellationToken lifetime = default)
    {
        _dispatch = dispatch;
        _apply = apply;
        _lifetime = lifetime;
        _heartbeat = heartbeat;
        _interval = interval ?? TimeSpan.FromMilliseconds(200);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _pump = Task.Run(PumpAsync, CancellationToken.None);
    }

    public void Report(T value)
    {
        lock (_gate)
        {
            if (!_accepting || _lifetime.IsCancellationRequested) return;
            _latest = value;
            _hasValue = true;
            _pending = true;
        }
    }

    private bool HasPending { get { lock (_gate) return _pending; } }
    private bool NeedsTick { get { lock (_gate) return _pending || _heartbeat && _hasValue; } }

    private void DeliverLatest()
    {
        T value;
        lock (_gate)
        {
            if (!_pending && !(_heartbeat && _hasValue)) return;
            value = _latest!;
            _pending = false;
        }
        if (!_lifetime.IsCancellationRequested) _apply(value);
    }

    private async Task PumpAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                if (NeedsTick)
                    await _dispatch(DeliverLatest).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) _accepting = false;
        _stop.Cancel();
        try
        {
            await _pump.ConfigureAwait(false);
            if (HasPending && !_lifetime.IsCancellationRequested)
                await _dispatch(DeliverLatest).ConfigureAwait(false);
        }
        finally { _stop.Dispose(); }
    }
}
