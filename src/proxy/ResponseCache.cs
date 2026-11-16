namespace Pad.Proxy.Caching;

public sealed record CachedResponse(
    byte[] Body, string? ContentType, string ServedBy, DateTimeOffset Expires);

public sealed class ResponseCache(int maxEntries, TimeSpan ttl, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, CachedResponse> _items = new();
    private readonly object _lock = new();
    private long _generation;

    public long Generation { get { lock (_lock) return _generation; } }
    public int Count { get { lock (_lock) return _items.Count; } }

    public static string Key(string path, string? query, string? accept) =>
        $"GET|{path}|{query}|{accept}";

    public bool TryGet(string key, out CachedResponse? hit)
    {
        lock (_lock)
        {
            if (_items.TryGetValue(key, out hit) && hit.Expires > _time.GetUtcNow())
                return true;
            _items.Remove(key);
            hit = null;
            return false;
        }
    }

    // genAtStart = Generation citită ÎNAINTE de a trimite cererea către warehouse
    public void Set(string key, byte[] body, string? contentType, string servedBy, long genAtStart)
    {
        lock (_lock)
        {
            if (genAtStart != _generation) return;   // a avut loc o scriere între timp

            if (!_items.ContainsKey(key) && _items.Count >= maxEntries)
            {
                var now = _time.GetUtcNow();
                foreach (var k in _items.Where(kv => kv.Value.Expires <= now)
                                        .Select(kv => kv.Key).ToList())
                    _items.Remove(k);
                if (_items.Count >= maxEntries)
                    _items.Remove(_items.MinBy(kv => kv.Value.Expires).Key);
            }

            _items[key] = new CachedResponse(body, contentType, servedBy, _time.GetUtcNow() + ttl);
        }
    }

    public void InvalidateAll()
    {
        lock (_lock) { _generation++; _items.Clear(); }
    }
}