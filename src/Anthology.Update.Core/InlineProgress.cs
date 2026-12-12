namespace Anthology.Update.Core;

// Adapts progress without capturing a UI SynchronizationContext. Only the final
// consumer should schedule UI work; intermediate adapters must preserve order.
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
