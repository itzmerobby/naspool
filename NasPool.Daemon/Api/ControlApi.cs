using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NasPool.Core;
using NasPool.Protocol;

namespace NasPool.Api;

/// <summary>Turns HTTP requests into PoolService calls. The routes are listed in Protocol.cs.</summary>
public sealed class ControlApi(PoolService service, ILogger<ControlApi> logger)
{
    private static readonly ProtocolJson Json = ProtocolJson.Default;

    // Requests that change things run one at a time. Reads never wait.
    private readonly SemaphoreSlim _writes = new(1, 1);

    public async Task Handle(HttpContext ctx)
    {
        try
        {
            await Route(ctx);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("{Method} {Path} cancelled by the client", ctx.Request.Method, ctx.Request.Path);
        }
        catch (PoolException e) { await Error(ctx, e.Status, e.Message); }
        catch (Exception e) when (e is ArgumentException or FormatException or JsonException or BadHttpRequestException)
        {
            await Error(ctx, 400, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Error(ctx, 500, e.Message);
        }
        catch (Exception e)
        {
            logger.LogError(e, "{Method} {Path} failed", ctx.Request.Method, ctx.Request.Path);
            await Error(ctx, 500, "Request failed, see the naspoold log");
        }
    }

    private async Task Route(HttpContext ctx)
    {
        var method = ctx.Request.Method;
        var path = ctx.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var ct = ctx.RequestAborted;

        switch (path)
        {
            case ["v1", "devices"] when method == "GET":
                await Reply(ctx, service.Devices(), Json.DeviceInfoArray);
                break;
            case ["v1", "devices"] when method == "POST":
                var add = await Body(ctx, Json.AddDevice);
                await Reply(ctx, await Write(() => Task.FromResult(service.AddDevice(add)), ct), Json.DeviceInfo);
                break;
            case ["v1", "devices", var key] when method == "DELETE":
                await Reply(ctx, await Write(() => service.RemoveDevice(key, ct), ct), Json.RemoveResult);
                break;
            case ["v1", "rebalance"] when method == "POST":
                var rebalance = await Body(ctx, Json.Rebalance);
                await Reply(ctx, await Write(() => service.Rebalance(rebalance, ct), ct), Json.RebalanceResult);
                break;
            case ["v1", "files"] when method == "GET":
                var file = ctx.Request.Query["path"].ToString();
                if (file.Length == 0) throw new ArgumentException("path is required");
                await Reply(ctx, service.Locate(file), Json.FileLocation);
                break;
            case ["v1", "verify"] when method == "POST":
                await Reply(ctx, await Write(() => Task.FromResult(service.Verify()), ct), Json.VerifyResult);
                break;
            case ["v1", "gc"] when method == "POST":
                var collect = await Body(ctx, Json.Collect);
                await Reply(ctx, await Write(() => Task.FromResult(service.Collect(collect)), ct), Json.CollectResult);
                break;
            case ["v1", "backup"] when method == "POST":
                await Write(() => { service.Backup(); return Task.FromResult(true); }, ct);
                ctx.Response.StatusCode = 204;
                break;
            default:
                await Error(ctx, 404, $"No such endpoint: {method} {ctx.Request.Path}");
                break;
        }
    }

    private async Task<T> Write<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _writes.WaitAsync(ct);
        // Off the request thread: most of this work is synchronous file access.
        try { return await Task.Run(work, ct); }
        finally { _writes.Release(); }
    }

    private static async Task<T> Body<T>(HttpContext ctx, JsonTypeInfo<T> type) =>
        await JsonSerializer.DeserializeAsync(ctx.Request.Body, type, ctx.RequestAborted)
        ?? throw new ArgumentException("A JSON body is required");

    private static Task Reply<T>(HttpContext ctx, T value, JsonTypeInfo<T> type) =>
        ctx.Response.WriteAsJsonAsync(value, type, cancellationToken: ctx.RequestAborted);

    private static Task Error(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        return Reply(ctx, new ApiError(message), Json.ApiError);
    }
}
