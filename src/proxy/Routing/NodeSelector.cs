using System.Collections.Concurrent;

namespace Pad.Proxy.Routing;

public sealed class NodeSelector(IEnumerable<string> nodes, TimeSpan cooldown, TimeProvider? time = null)
{
    private readonly string[] _nodes = nodes.ToArray();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sickUntil = new();
    private readonly ConcurrentDictionary<string, bool> _unhealthy = new();
    private int _counter;

    public IReadOnlyList<string> Nodes => _nodes;

    public string NameOf(string n) => $"warehouse-{Array.IndexOf(_nodes, n) + 1}";

    public bool IsInCooldown(string n) =>
        _sickUntil.TryGetValue(n, out var until) && until > _time.GetUtcNow();

    public void MarkSick(string n) => _sickUntil[n] = _time.GetUtcNow() + cooldown;

    public void SetHealthy(string n, bool healthy)
    {
        if (healthy) _unhealthy.TryRemove(n, out _);
        else _unhealthy[n] = true;
    }

    public bool IsAvailable(string n) => !IsInCooldown(n) && !_unhealthy.ContainsKey(n);

    public string[] SickNames() =>
        _nodes.Where(n => !IsAvailable(n)).Select(NameOf).ToArray();

    public string? Next(HashSet<string> tried)
    {
        var candidates = _nodes.Where(n => !tried.Contains(n) && IsAvailable(n)).ToList();
        if (candidates.Count == 0)                       // ultima soluție
            candidates = _nodes.Where(n => !tried.Contains(n)).ToList();
        if (candidates.Count == 0) return null;

        int i = Interlocked.Increment(ref _counter);
        return candidates[(i & 0x7FFFFFFF) % candidates.Count];
    }
}