using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NasPool.Devices;
using NasPool.Internal;
using NasPool.InternalServiceProtocol;
using NasPool.Sdk;

namespace NasPool.Internal;

public sealed class NasPoolSocketServer(
    IServiceProvider serviceProvider,
    StorageCandidateStore candidates,
    ILogger<NasPoolSocketServer> logger) : BackgroundService
{
    public const string SocketPath = NasPoolClient.DefaultSocketPath;
    private Socket? _listener;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = SocketPath;
        PrepareSocket(path);

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(path));
        _listener.Listen(128);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                          UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to set Unix file mode on {SocketPath}", path);
            }
        }

        logger.LogInformation("NISP socket server listening on {SocketPath}", SocketPath);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var clientSocket = await _listener.AcceptAsync(stoppingToken);
                _ = Task.Run(() => HandleClientAsync(clientSocket, stoppingToken), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _listener.Dispose();
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    private async Task HandleClientAsync(Socket clientSocket, CancellationToken stoppingToken)
    {
        using (clientSocket)
        {
            using var stream = new NetworkStream(clientSocket, true);
            using var reader = new StreamReader(stream);
            using var writer = new StreamWriter(stream) { AutoFlush = true };

            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(stoppingToken);
                    if (line == null) break;

                    Message? message = NasPoolClient.ParseMessage(line);
                    if (message == null) continue;

                    switch (message)
                    {
                        case Ping ping:
                            var pongJson = JsonSerializer.Serialize(new Pong(ping.Sequence));
                            await writer.WriteLineAsync(pongJson.AsMemory(), stoppingToken);
                            break;
                        case ClientEndSession:
                            var desJson = JsonSerializer.Serialize(new DaemonEndSession());
                            await writer.WriteLineAsync(desJson.AsMemory(), stoppingToken);
                            return;
                        case DaemonEndSession:
                            return;
                        case ProcedureCall<JsonElement> call:
                            await HandleProcedureCallAsync(call, writer, stoppingToken);
                            break;
                        default:
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Error handling NISP client connection");
            }
        }
    }

    private async Task HandleProcedureCallAsync(ProcedureCall<JsonElement> call, StreamWriter writer, CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var poolService = scope.ServiceProvider.GetRequiredService<PoolService>();

        try
        {
            object? result = null;
            switch (call.Procedure)
            {
                case "devices" or "v1/devices" or "devices.list":
                    result = poolService.Devices();
                    break;
                case "devices.add":
                    var addBody = JsonSerializer.Deserialize<AddDevice>(call.Params.GetRawText()) ?? throw new ArgumentException("Invalid body");
                    result = poolService.AddDevice(addBody);
                    break;
                case "devices.remove":
                    var removeKey = call.Params.ValueKind == JsonValueKind.String ? call.Params.GetString()! : call.Params.GetProperty("key").GetString()!;
                    result = await poolService.RemoveDevice(removeKey, ct);
                    break;
                case "rebalance":
                    var rebBody = JsonSerializer.Deserialize<Rebalance>(call.Params.GetRawText()) ?? throw new ArgumentException("Invalid body");
                    result = await poolService.Rebalance(rebBody, ct);
                    break;
                case "files.locate" or "locate":
                    var locPath = call.Params.ValueKind == JsonValueKind.String ? call.Params.GetString()! : call.Params.GetProperty("path").GetString()!;
                    result = poolService.Locate(locPath);
                    break;
                case "verify":
                    result = poolService.Verify();
                    break;
                case "gc" or "collect":
                    var colBody = JsonSerializer.Deserialize<Collect>(call.Params.GetRawText()) ?? throw new ArgumentException("Invalid body");
                    result = poolService.Collect(colBody);
                    break;
                case "backup":
                    poolService.Backup();
                    result = null;
                    break;
                case "internal.naspool-watcherd.initial":
                    {
                        var found = JsonSerializer.Deserialize<List<StorageCandidateEvent>>(call.Params.GetRawText())
                                    ?? throw new ArgumentException("Expected a list of storage candidates");
                        candidates.Initial(found);
                        var devicePool = scope.ServiceProvider.GetRequiredService<DevicePool>();
                        devicePool.Online(force: true);
                        logger.LogInformation("Watcher initial scan: {Count} candidate(s), {Roots} mount root(s)",
                            found.Count, candidates.Roots().Count);
                        result = null;
                        break;
                    }
                case "internal.naspool-watcherd.incremental":
                    {
                        var ev = JsonSerializer.Deserialize<StorageCandidateEvent>(call.Params.GetRawText())
                                 ?? throw new ArgumentException("Expected a storage candidate event");
                        candidates.Incremental(ev);
                        var devicePool = scope.ServiceProvider.GetRequiredService<DevicePool>();
                        devicePool.Online(force: true);
                        logger.LogInformation("Watcher event [{Action}] on {DeviceName}; {Roots} mount root(s)",
                            ev.Action, ev.DeviceName, candidates.Roots().Count);
                        result = null;
                        break;
                    }
                default:
                    throw new ArgumentException($"Unknown procedure: {call.Procedure}");
            }

            var resMsg = JsonSerializer.Serialize(new ProcedureResult<object?>(call.InvocationId, result));
            await writer.WriteLineAsync(resMsg.AsMemory(), ct);

            var compMsg = JsonSerializer.Serialize(new ProcedureCompletion<object>(call.InvocationId));
            await writer.WriteLineAsync(compMsg.AsMemory(), ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Procedure call {Procedure} failed", call.Procedure);
            var errMsg = JsonSerializer.Serialize(new ProcedureResult<object>(call.InvocationId, new { error = ex.Message }));
            await writer.WriteLineAsync(errMsg.AsMemory(), ct);

            var compMsg = JsonSerializer.Serialize(new ProcedureCompletion<object>(call.InvocationId));
            await writer.WriteLineAsync(compMsg.AsMemory(), ct);
        }
    }

    private static void PrepareSocket(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) return;

        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
        }
        catch (SocketException)
        {
            File.Delete(path);
            return;
        }
        throw new IOException($"Another NISP server is already listening on {path}");
    }
}
