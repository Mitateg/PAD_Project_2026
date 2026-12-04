namespace Pad.Proxy.Routing;

public sealed class HealthChecker(NodeSelector selector, IHttpClientFactory factory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            do
            {
                await Task.WhenAll(selector.Nodes.Select(n => CheckAsync(n, ct)));
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    private async Task CheckAsync(string node, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var resp = await factory.CreateClient("warehouse").GetAsync(node + "/health", cts.Token);
            selector.SetHealthy(node, resp.IsSuccessStatusCode);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            selector.SetHealthy(node, false);
        }
    }
}