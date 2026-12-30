using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NasPool.Protocol;

/// <summary>An HttpClient that talks to naspoold through its Unix socket.</summary>
public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(ControlSocket.Path), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    })
    {
        BaseAddress = new Uri("http://naspool/"), // the host name is not used
        Timeout = Timeout.InfiniteTimeSpan,       // a rebalance can take hours
    };

    public async Task<T> Send<T>(HttpMethod method, string url, JsonTypeInfo<T> result, HttpContent? body = null)
    {
        using var response = await Send(method, url, body);
        return (await response.Content.ReadFromJsonAsync(result))!;
    }

    public async Task<HttpResponseMessage> Send(HttpMethod method, string url, HttpContent? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body };
        var response = await _http.SendAsync(request);
        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            string? error = null;
            try { error = JsonSerializer.Deserialize(text, ProtocolJson.Default.ApiError)?.Error; }
            catch (JsonException) { }
            throw new ApiException(error ?? $"naspoold answered {(int)response.StatusCode}");
        }
    }

    public void Dispose() => _http.Dispose();
}

public sealed class ApiException(string message) : Exception(message);
