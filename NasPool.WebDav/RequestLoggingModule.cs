using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pantheon;
using Pantheon.AspNet;
using Pantheon.Logging;

namespace NasPool.WebDav;

/// <summary>Logs every HTTP request with status and duration, including rejected auth attempts.</summary>
public sealed class RequestLoggingModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(LoggingModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder) { }

    public void ConfigureApplication(ModularWebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILogger<RequestLoggingModule>>();
        app.Use(async (ctx, next) =>
        {
            var sw = Stopwatch.StartNew();
            await next();
            sw.Stop();
            logger.LogInformation("WebDAV {Method} {Path} -> {Status} in {ElapsedMs} ms",
                ctx.Request.Method, ctx.Request.Path, ctx.Response.StatusCode, sw.ElapsedMilliseconds);
        });
    }
}
