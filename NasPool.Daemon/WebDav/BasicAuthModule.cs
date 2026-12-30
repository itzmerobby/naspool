using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NasPool.Api;
using NasPool.Core;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.WebDav;

/// <summary>HTTP Basic authentication using the single configured account.</summary>
public sealed class BasicAuthModule(Config config) : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(ConfigModule), typeof(ControlApiModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder) { }

    public void ConfigureApplication(ModularWebApplication app)
    {
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes($"{config.Username}:{config.Password}"));
        var logger = app.Services.GetRequiredService<ILogger<BasicAuthModule>>();
        app.Use(async (ctx, next) =>
        {
            if (AuthenticationHeaderValue.TryParse(ctx.Request.Headers.Authorization, out var h)
                && h.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) && h.Parameter != null)
            {
                var buffer = new byte[h.Parameter.Length];
                if (Convert.TryFromBase64String(h.Parameter, buffer, out var n)
                    && CryptographicOperations.FixedTimeEquals(SHA256.HashData(buffer.AsSpan(0, n)), expected))
                {
                    await next();
                    return;
                }
            }
            logger.LogDebug("Unauthorized {Method} {Path} from {Remote}",
                ctx.Request.Method, ctx.Request.Path, ctx.Connection.RemoteIpAddress);
            ctx.Response.StatusCode = 401;
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"naspool\", charset=\"UTF-8\"";
        });
    }
}
