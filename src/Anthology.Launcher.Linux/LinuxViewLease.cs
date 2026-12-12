namespace Anthology.Launcher;

// Shared services were designed for a single desktop window. Do not expose a second
// interactive view that could edit profiles or start another update concurrently.
public sealed class LinuxViewLease
{
    private int _held;
    public bool TryAcquire() => Interlocked.CompareExchange(ref _held, 1, 0) == 0;
    public void Release() => Interlocked.Exchange(ref _held, 0);
}
