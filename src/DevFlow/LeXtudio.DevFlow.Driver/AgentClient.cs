using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeXtudio.DevFlow.Driver;

public sealed class AgentClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public AgentClient(string host = "localhost", int port = 9223)
    {
        _baseUrl = $"http://{host}:{port}";
        _http = AgentHttpClient.Create(TimeSpan.FromSeconds(30));
    }

    public string BaseUrl => _baseUrl;

    public async Task<AgentStatus?> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        return await GetAsync<AgentStatus>("/api/v1/agent/status", cancellationToken).ConfigureAwait(false);
    }

    public async Task<JsonElement?> GetTreeAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(new Uri(_baseUrl + "/api/v1/ui/tree"), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public async Task<JsonElement?> GetElementAsync(string elementId, CancellationToken cancellationToken = default)
    {
        var url = new Uri(_baseUrl + $"/api/v1/ui/elements/{Uri.EscapeDataString(elementId)}");
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public async Task<bool> TapAsync(string elementId, CancellationToken cancellationToken = default)
    {
        var content = CreateContent(new { id = elementId });
        using var response = await DevFlowMutation
            .SendAsync(_http, HttpMethod.Post, _baseUrl + "/api/v1/ui/actions/tap", content, cancellationToken)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<JsonElement?> GetWebViewContextsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(new Uri(_baseUrl + "/api/v1/webview/contexts"), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public async Task<byte[]?> GetWebViewScreenshotAsync(string? contextId = null, CancellationToken cancellationToken = default)
    {
        var path = "/api/v1/webview/screenshot";
        if (!string.IsNullOrWhiteSpace(contextId))
            path += "?context=" + Uri.EscapeDataString(contextId);
        using var response = await _http.GetAsync(new Uri(_baseUrl + path), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<JsonElement?> SendWebViewCdpCommandAsync(string method, JsonElement? @params = null, string? contextId = null, CancellationToken cancellationToken = default)
    {
        var payload = CreateContent(new { context = contextId, method, @params });
        using var response = await DevFlowMutation
            .SendAsync(_http, HttpMethod.Post, _baseUrl + "/api/v1/webview/cdp", payload, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public async Task<JsonElement?> ListExtensionsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(new Uri(_baseUrl + "/api/v1/invoke/actions"), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public async Task<(bool Success, JsonElement Result)> CallExtensionAsync(string name, JsonElement[]? args = null, CancellationToken cancellationToken = default)
    {
        var payload = CreateContent(new { args });
        using var response = await DevFlowMutation
            .SendAsync(
                _http,
                HttpMethod.Post,
                _baseUrl + $"/api/v1/invoke/actions/{Uri.EscapeDataString(name)}",
                payload,
                cancellationToken)
            .ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        return (response.IsSuccessStatusCode, document.RootElement.Clone());
    }

    public void Dispose() => _http.Dispose();

    // Not JsonContent, which is sent in chunks: the agent's server does not read a chunked body.
    private StringContent CreateContent<T>(T body)
        => new(JsonSerializer.Serialize(body, _jsonOptions), Encoding.UTF8, "application/json");

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(new Uri(_baseUrl + path), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(_jsonOptions, cancellationToken).ConfigureAwait(false);
    }
}
