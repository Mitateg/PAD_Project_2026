using Pad.Common;
using Pad.Proxy;
using Pad.Proxy.Caching;
using Pad.Proxy.Clients;
using Pad.Proxy.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseUrls($"http://0.0.0.0:{Constants.ProxyPort}");
builder.Logging.AddSimpleConsole(o => o.IncludeScopes = true);   // ca să apară CorrelationId
builder.Services.AddHttpClient("warehouse", c => c.Timeout = Constants.ProxyRequestTimeout);

var nodeUrls = (Environment.GetEnvironmentVariable("PAD_WAREHOUSE_NODES")
    ?? "http://localhost:5001,http://localhost:5002,http://localhost:5003")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddSingleton(new NodeSelector(nodeUrls, Constants.NodeFailureCooldown));
builder.Services.AddSingleton(new ResponseCache(maxEntries: 500, Constants.CacheTtl));
builder.Services.AddSingleton<ProxyStats>();
builder.Services.AddSingleton(sp => RedisContext.Create(
    Environment.GetEnvironmentVariable("PAD_REDIS"),
    sp.GetRequiredService<ILoggerFactory>().CreateLogger("Redis")));
builder.Services.AddSingleton<ClientRegistry>();
builder.Services.AddHostedService<ClientRecorder>();
builder.Services.AddHostedService<HealthChecker>();

var app = builder.Build();

var stats = app.Services.GetRequiredService<ProxyStats>();
var clients = app.Services.GetRequiredService<ClientRegistry>();

// Correlation id + statistici + evidența clienților (fără așteptare după Redis)
app.Use(async (ctx, next) =>
{
    var cid = ctx.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(cid)) cid = Guid.NewGuid().ToString("N");
    ctx.Items["cid"] = cid;
    ctx.Response.Headers["X-Correlation-Id"] = cid;

    stats.Request();

    var clientId = ctx.Request.Headers["X-Client-Id"].ToString();
    if (string.IsNullOrWhiteSpace(clientId))
        clientId = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    clients.Touch(clientId, ctx.Request.Path.ToString());

    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = cid }))
        await next();
});

app.MapGet("/health", (RedisContext redis, NodeSelector sel) => Results.Json(new
{
    status = "healthy",
    redis = redis.Db is not null ? "connected" : "unavailable",
    warehouseNodes = sel.Nodes
}));

app.MapGet("/proxy/clients", async (ClientRegistry r) => Results.Json(await r.GetAllAsync()));

app.MapGet("/proxy/stats", (ProxyStats s, NodeSelector sel, ResponseCache c) => Results.Json(new
{
    totalRequests = s.Total,
    cacheHits = s.Hits,
    cacheMisses = s.Misses,
    cacheEntries = c.Count,
    requestsPerNode = s.PerNode,
    sickNodes = sel.SickNames()
}));

app.Map("/{**path}", ProxyHandler.HandleAsync);

app.Run();

public partial class Program { }   // pentru WebApplicationFactory<Program> în teste