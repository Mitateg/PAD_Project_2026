using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;

namespace Pad.McpServer;

/// <summary>
/// Singurul loc care vorbeste cu sistemul: trimite cereri HTTP la proxy (gateway-ul).
/// Serverul nu cunoaste adresele warehouse-urilor si nici Cassandra: proxy-ul face rutarea,
/// load balancing-ul si cache-ul, ca pentru orice alt client (curl, src/client).
/// </summary>
internal static class Gateway
{
    /// <summary>
    /// Adresa proxy-ului. Local: http://localhost:8080. In cloud se schimba doar ea, codul nu:
    /// GATEWAY_URL=http://&lt;IP public pad-edge&gt;:8080 (setata in claude_desktop_config.json).
    /// </summary>
    public static readonly string Url =
        (Environment.GetEnvironmentVariable("GATEWAY_URL") ?? "http://localhost:8080").TrimEnd('/');

    // Un singur HttpClient pentru tot procesul: asa se refolosesc conexiunile.
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri(Url + "/"),
            Timeout = TimeSpan.FromSeconds(30),
        };
        // Warehouse-ul poate raspunde si XML; noi vrem JSON.
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        // Proxy-ul numara clientii in Redis dupa X-Client-Id (/proxy/clients).
        http.DefaultRequestHeaders.Add("X-Client-Id",
            Environment.GetEnvironmentVariable("PAD_CLIENT_ID") ?? "mcp-server");
        // Antetul From, ca in schema din enuntul Lab 3.
        http.DefaultRequestHeaders.From = "mcp-server@pad.local";
        return http;
    }

    /// <summary>
    /// Trimite o cerere si intoarce corpul JSON ca text, sau null la 404 ("nu exista" nu e o eroare).
    /// Orice alta problema devine McpException: DOAR mesajul unei McpException ajunge la model;
    /// la orice alta exceptie, modelul primeste doar un mesaj generic si nu poate corecta nimic.
    /// </summary>
    public static async Task<string?> SendAsync(HttpMethod method, string pathAndQuery,
        object? body = null, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(method, pathAndQuery.TrimStart('/'));
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            throw new McpException($"Proxy-ul de la {Url} nu poate fi contactat: {error.Message}");
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            int code = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            // Warehouse-ul explica 400-urile in corp (ex. "id must be a positive integer"):
            // le dam modelului, ca sa-si poata corecta singur argumentele.
            if (code >= 400)
                throw new McpException($"Proxy-ul a raspuns {code} pentru {method} /{pathAndQuery.TrimStart('/')}: {Shorten(text)}");

            return text.Length == 0 ? $"{{\"status\":{code}}}" : text;
        }
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "...";
}
