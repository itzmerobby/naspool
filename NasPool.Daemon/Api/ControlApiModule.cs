using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NasPool.Blobs;
using NasPool.Protocol;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.Api;

/// <summary>
/// Serves the API to requests arriving on the Unix socket. It must be in the pipeline before
/// Basic auth and WebDAV: access to the socket is controlled by file permissions instead.
/// </summary>
public sealed class ControlApiModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<PoolService>();
        builder.Services.AddSingleton<ControlApi>();
    }

    public void ConfigureApplication(ModularWebApplication app)
    {
        PrepareSocket(ControlSocket.Path);

        var api = app.Services.GetRequiredService<ControlApi>();
        var logger = app.Services.GetRequiredService<ILogger<ControlApiModule>>();

        app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.Register(() =>
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(ControlSocket.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                                         UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            logger.LogInformation("API listening on {Socket}", ControlSocket.Path);
        });

        app.Use((HttpContext ctx, RequestDelegate next) => FromSocket(ctx) ? api.Handle(ctx) : next(ctx));
    }

    /// <summary>True only for connections that really came in through the Unix socket.</summary>
    private static bool FromSocket(HttpContext ctx) =>
        ctx.Features.Get<IConnectionSocketFeature>()?.Socket.AddressFamily == AddressFamily.Unix;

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
            File.Delete(path); // left over from a crash
            return;
        }
        throw new IOException($"Another naspoold is already listening on {path}");
    }
}
