using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using NasPool.InternalServiceProtocol;

namespace NasPool.Sdk;

public sealed class NasPoolClient : IAsyncDisposable, IDisposable
{
    private readonly Stream _stream;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly bool _ownsStream;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveLoop;
    private readonly ConcurrentDictionary<string, IPendingCall> _pendingCalls = new();

    public NasPoolClient(Stream stream, bool ownsStream = true)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _reader = new StreamReader(_stream, leaveOpen: !ownsStream);
        _writer = new StreamWriter(_stream, leaveOpen: !ownsStream) { AutoFlush = true };
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    public const string DefaultSocketPath = "/run/naspool.sock";

    public static async Task<NasPoolClient> ConnectAsync(CancellationToken ct = default)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(DefaultSocketPath), ct);
            var stream = new NetworkStream(socket, true);
            return new NasPoolClient(stream, true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task SendAsync(Message message, CancellationToken ct = default)
    {
        string json = message switch
        {
            Ping p => JsonSerializer.Serialize(p),
            Pong p => JsonSerializer.Serialize(p),
            ClientEndSession ces => JsonSerializer.Serialize(ces),
            DaemonEndSession des => JsonSerializer.Serialize(des),
            _ => JsonSerializer.Serialize(message, message.GetType())
        };
        await _writer.WriteLineAsync(json.AsMemory(), ct);
    }

    public static Message? ParseMessage(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        
        string? type = null;
        if (root.TryGetProperty("type", out var t) || root.TryGetProperty("Type", out t))
        {
            type = t.GetString();
        }

        return type switch
        {
            "ping" => JsonSerializer.Deserialize<Ping>(line),
            "pong" => JsonSerializer.Deserialize<Pong>(line),
            "ces" => JsonSerializer.Deserialize<ClientEndSession>(line),
            "des" => JsonSerializer.Deserialize<DaemonEndSession>(line),
            "pcc" => JsonSerializer.Deserialize<ProcedureCall<JsonElement>>(line),
            "pcca" => JsonSerializer.Deserialize<ProcedureCallAcknowledged<JsonElement>>(line),
            "pcd" => JsonSerializer.Deserialize<ProcedureCompletion<JsonElement>>(line),
            "pcr" => JsonSerializer.Deserialize<ProcedureResult<JsonElement>>(line),
            _ => null
        };
    }

    public async Task<Message?> ReceiveAsync(CancellationToken ct = default)
    {
        string? line = await _reader.ReadLineAsync(ct);
        if (line == null) return null;
        return ParseMessage(line);
    }

    public async Task<TResult> CallAsync<TParams, TResult>(string procedure, TParams parameters, CancellationToken ct = default)
    {
        var invocationId = Guid.NewGuid().ToString();
        var pendingCall = new PendingCall<TResult>();
        _pendingCalls[invocationId] = pendingCall;

        try
        {
            var callMsg = new ProcedureCall<TParams>(invocationId, procedure, parameters);
            await SendAsync(callMsg, ct);

            using var reg = ct.Register(() => 
            {
                if (_pendingCalls.TryRemove(invocationId, out var c))
                {
                    c.SetException(new OperationCanceledException(ct));
                }
            });

            return await pendingCall.Task;
        }
        catch
        {
            _pendingCalls.TryRemove(invocationId, out _);
            throw;
        }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                string? line = await _reader.ReadLineAsync(_cts.Token);
                if (line == null) break;

                Message? message = ParseMessage(line);
                if (message == null) continue;

                switch (message)
                {
                    case ProcedureResult<JsonElement> res:
                        if (_pendingCalls.TryGetValue(res.InvocationId, out var call))
                        {
                            call.SetResult(res.Data);
                        }
                        break;
                    case ProcedureCompletion<JsonElement> comp:
                        if (_pendingCalls.TryRemove(comp.InvocationId, out var c))
                        {
                            c.SetCompleted();
                        }
                        break;
                    case Ping ping:
                        await SendAsync(new Pong(ping.Sequence), _cts.Token);
                        break;
                    case DaemonEndSession:
                        _cts.Cancel();
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            foreach (var kvp in _pendingCalls)
            {
                kvp.Value.SetException(ex);
            }
            _pendingCalls.Clear();
        }
    }

    public async Task PingAsync(long sequence, CancellationToken ct = default)
    {
        await SendAsync(new Ping(sequence), ct);
    }

    public async Task EndSessionAsync(CancellationToken ct = default)
    {
        await SendAsync(new ClientEndSession(), ct);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _receiveLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
        if (_ownsStream)
        {
            _writer.Dispose();
            _reader.Dispose();
            _stream.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { await _receiveLoop; } catch { }
        _cts.Dispose();
        if (_ownsStream)
        {
            _writer.Dispose();
            _reader.Dispose();
            await _stream.DisposeAsync();
        }
    }

    private interface IPendingCall
    {
        void SetResult(JsonElement data);
        void SetException(Exception exception);
        void SetCompleted();
    }

    private sealed class PendingCall<TResult> : IPendingCall
    {
        private readonly TaskCompletionSource<TResult> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TResult? _result;
        private bool _hasResult;

        public Task<TResult> Task => _tcs.Task;

        public void SetResult(JsonElement data)
        {
            try
            {
                _result = JsonSerializer.Deserialize<TResult>(data.GetRawText());
                _hasResult = true;
            }
            catch (Exception ex)
            {
                _tcs.TrySetException(ex);
            }
        }

        public void SetException(Exception exception)
        {
            _tcs.TrySetException(exception);
        }

        public void SetCompleted()
        {
            if (_hasResult)
            {
                _tcs.TrySetResult(_result!);
            }
            else
            {
                _tcs.TrySetResult(default!);
            }
        }
    }
}
