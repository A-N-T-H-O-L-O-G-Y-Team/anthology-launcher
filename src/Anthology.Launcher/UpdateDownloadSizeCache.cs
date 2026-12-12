using System.Runtime.CompilerServices;
using Anthology.Update.Core;

namespace Anthology.Launcher;

// Check results are immutable snapshots. Do not normalize tens of thousands of
// file paths again on every render. A new check (including record copies with a
// changed repair set) has its own reference/key; old snapshots can be collected.
internal sealed class UpdateDownloadSizeCache
{
    private readonly ConditionalWeakTable<PackageUpdate, Size> _sizes = new();
    public long Get(PackageUpdate package) => _sizes.GetValue(package, static p => new(p.DownloadSize)).Value;
    private sealed record Size(long Value);
}
