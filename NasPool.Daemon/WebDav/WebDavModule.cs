using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NasPool.Data;
using NasPool.Core;
using NasPool.Devices;
using NasPool.Protocol;
using NasPool.Blobs;
using Pantheon;
using Pantheon.AspNet;
using Pantheon.Logging;

namespace NasPool.WebDav;

/// <summary>Configures Kestrel and exposes the WebDAV handler as the terminal middleware.</summary>
public sealed class WebDavModule(Config config)
    : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule), typeof(BasicAuthModule), typeof(LoggingModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder)
    {
        builder.WebHost.UseKestrelHttpsConfiguration();
        // WebDAV on the network, plus the API on a local socket.
        builder.WebHost.UseUrls(config.Listen, "http://unix:" + ControlSocket.Path);
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = null); // NAS uploads can be huge
        builder.Services.AddSingleton<WebDav>();
    }

    public void ConfigureApplication(ModularWebApplication app)
    {
        if (config.Password.Length == 0)
            throw new ArgumentException("Set \"Password\" in naspool.json or the NASPOOL_PASSWORD environment variable.");

        var dav = app.Services.GetRequiredService<WebDav>();
        var pool = app.Services.GetRequiredService<DevicePool>();
        var catalog = app.Services.GetRequiredService<Catalog>();
        ((Microsoft.AspNetCore.Builder.IApplicationBuilder)app).Run(dav.Handle);
        Console.WriteLine($"Serving on {config.Listen} ({pool.Online(force: true).Count}/{catalog.Devices().Count} devices online)");
    }
}
