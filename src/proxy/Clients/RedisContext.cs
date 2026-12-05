// RedisContext.cs
using StackExchange.Redis;
namespace Pad.Proxy.Clients;

public sealed class RedisContext(ConnectionMultiplexer? redis, IDatabase? db)
{
    public ConnectionMultiplexer? Redis => redis;
    public IDatabase? Db => db;

    public static RedisContext Create(string? url, ILogger log)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            log.LogWarning("PAD_REDIS is not configured. Client tracking disabled.");
            return new(null, null);
        }
        try
        {
            var o = ConfigurationOptions.Parse(url);
            o.AbortOnConnectFail = false;
            o.ConnectRetry = 1;
            o.ConnectTimeout = 2000;
            o.AsyncTimeout = 500;
            o.SyncTimeout = 500;
            o.BacklogPolicy = BacklogPolicy.FailFast;
            var r = ConnectionMultiplexer.Connect(o);
            log.LogInformation("Redis connection initialized.");
            return new(r, r.GetDatabase());
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Redis unavailable. Client tracking disabled.");
            return new(null, null);
        }
    }
}