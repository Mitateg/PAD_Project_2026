// ClientRecorder.cs
using Pad.Common;
using StackExchange.Redis;
namespace Pad.Proxy.Clients;

public sealed class ClientRecorder(ClientRegistry registry, RedisContext redis, ILogger<ClientRecorder> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (redis.Db is null) return;
        try
        {
            await foreach (var e in registry.Reader.ReadAllAsync(ct))
            {
                try
                {
                    var key = (RedisKey)$"client:{e.ClientId}";
                    var now = e.At.ToString("O");

                    var batch = redis.Db.CreateBatch();          // pipeline: o singură rundă
                    var tasks = new Task[]
                    {
                        batch.HashSetAsync(key, "firstSeen", now, When.NotExists),
                        batch.HashSetAsync(key, "lastSeen", now),
                        batch.HashIncrementAsync(key, "requests"),
                        batch.HashSetAsync(key, "lastPath", e.Path),
                        batch.KeyExpireAsync(key, Constants.ClientRecordTtl),
                    };
                    batch.Execute();
                    await Task.WhenAll(tasks);
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Redis client tracking failed.");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}