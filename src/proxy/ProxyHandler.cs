using Pad.Proxy.Caching;
using Pad.Proxy.Routing;

namespace Pad.Proxy;

public static class ProxyHandler
{
	private static readonly string[] Forwarded = ["If-Modified-Since", "From"];

	public static async Task HandleAsync(
		HttpContext ctx, IHttpClientFactory factory, ResponseCache cache,
		NodeSelector selector, ProxyStats stats, ILoggerFactory loggerFactory)
	{
		var log = loggerFactory.CreateLogger("Pad.Proxy");
		var method = ctx.Request.Method;
		var isGet = HttpMethods.IsGet(method);
		var isWrite = HttpMethods.IsPost(method) || HttpMethods.IsPut(method)
				   || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method);
		var accept = ctx.Request.Headers.Accept.ToString();
		var cacheable = isGet && !ctx.Request.Path.StartsWithSegments("/update");
		var cid = ctx.Items["cid"] as string ?? "-";
		var key = ResponseCache.Key(ctx.Request.Path, ctx.Request.QueryString.Value, accept);

		if (cacheable && cache.TryGet(key, out var hit))
		{
			stats.Hit();
			ctx.Response.StatusCode = 200;
			if (hit!.ContentType is not null) ctx.Response.ContentType = hit.ContentType;
			ctx.Response.Headers["X-Cache"] = "HIT";
			ctx.Response.Headers["X-Served-By"] = hit.ServedBy;
			await ctx.Response.Body.WriteAsync(hit.Body);
			return;
		}
		if (cacheable) stats.Miss();

		var genAtStart = cache.Generation;     // citit înainte de orice apel către warehouse

		using var ms = new MemoryStream();
		await ctx.Request.Body.CopyToAsync(ms);
		var body = ms.ToArray();

		// finally acoperă succes, 5xx, timeout și 502: după o scriere cu rezultat
		// necunoscut, cache-ul se invalidează oricum (și crește generația)
		try
		{
			var tried = new HashSet<string>();
			string? node;
			while ((node = selector.Next(tried)) is not null)
			{
				tried.Add(node);

				using var req = new HttpRequestMessage(new HttpMethod(method),
					node + ctx.Request.Path + ctx.Request.QueryString);

				if (accept.Length > 0) req.Headers.TryAddWithoutValidation("Accept", accept);
				req.Headers.TryAddWithoutValidation("X-Correlation-Id", cid);
				foreach (var h in Forwarded)
					if (ctx.Request.Headers.TryGetValue(h, out var hv))
						req.Headers.TryAddWithoutValidation(h, hv.ToString());

				if (body.Length > 0)
				{
					req.Content = new ByteArrayContent(body);
					if (ctx.Request.ContentType is not null)
						req.Content.Headers.TryAddWithoutValidation("Content-Type", ctx.Request.ContentType);
				}

				var servedBy = selector.NameOf(node);
				stats.Served(servedBy);

				try
				{
					using var resp = await factory.CreateClient("warehouse").SendAsync(
						req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);

					if ((int)resp.StatusCode >= 500)
					{
						log.LogWarning("Node {Node} returned {Status}", servedBy, (int)resp.StatusCode);
						selector.MarkSick(node);
						continue;
					}

					var respBody = await resp.Content.ReadAsByteArrayAsync(ctx.RequestAborted);
					var contentType = resp.Content.Headers.ContentType?.ToString();

					if (cacheable && (int)resp.StatusCode == 200)
						cache.Set(key, respBody, contentType, servedBy, genAtStart);

					ctx.Response.StatusCode = (int)resp.StatusCode;
					if (contentType is not null) ctx.Response.ContentType = contentType;
					ctx.Response.Headers["X-Cache"] = "MISS";
					ctx.Response.Headers["X-Served-By"] = servedBy;
					await ctx.Response.Body.WriteAsync(respBody);
					return;
				}
				catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
				{
					if (ctx.RequestAborted.IsCancellationRequested) return;
					log.LogWarning(ex, "Node {Node} failed", servedBy);
					selector.MarkSick(node);
				}
			}

			ctx.Response.StatusCode = StatusCodes.Status502BadGateway;
		}
		finally
		{
			if (isWrite) cache.InvalidateAll();
		}
	}
}