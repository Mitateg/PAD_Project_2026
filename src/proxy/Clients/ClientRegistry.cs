// ClientRegistry.cs
using System.Threading.Channels;
using StackExchange.Redis;
namespace Pad.Proxy.Clients;

public sealed record ClientEvent(string ClientId, string Path, DateTime At);

public sealed class ClientRegistry(RedisContext redis, ILogger<ClientRegistry> log)
{
    private readonly Channel<ClientEvent> _channel = Channel.CreateBounded<ClientEvent>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<ClientEvent> Reader => _channel.Reader;

    // non-blocant: nu așteaptă Redis
    public void Touch(string clientId, string path) =>
        _channel.Writer.TryWrite(new ClientEvent(clientId, path, DateTime.UtcNow));

    public async Task<object> GetAllAsync()
    {
        if (redis.Redis is null || redis.Db is null)
            return new { error = "Redis unavailable", clients = Array.Empty<object>() };
        try
        {
            var server = redis.Redis.GetServer(redis.Redis.GetEndPoints().First());
            var clients = new List<object>();
            foreach (var key in server.Keys(pattern: "client:*"))
            {
                var fields = await redis.Db.HashGetAllAsync(key);
                var ttl = await redis.Db.KeyTimeToLiveAsync(key);
                clients.Add(new
                {
                    id = key.ToString()["client:".Length..],
                    data = fields.ToDictionary(f => f.Name.ToString(), f => f.Value.ToString()),
                    ttlSeconds = ttl?.TotalSeconds
                });
            }
            return new { count = clients.Count, clients };
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not retrieve Redis clients.");
            return new { error = "Could not retrieve clients", clients = Array.Empty<object>() };
        }
    }
}