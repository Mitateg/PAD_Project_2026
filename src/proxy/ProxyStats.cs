using System.Collections.Concurrent;

namespace Pad.Proxy;

public sealed class ProxyStats
{
    private long _total, _hits, _misses;
    public ConcurrentDictionary<string, long> PerNode { get; } = new();

    public void Request() => Interlocked.Increment(ref _total);
    public void Hit() => Interlocked.Increment(ref _hits);
    public void Miss() => Interlocked.Increment(ref _misses);
    public void Served(string node) => PerNode.AddOrUpdate(node, 1, (_, old) => old + 1);

    public long Total => Interlocked.Read(ref _total);
    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);
}