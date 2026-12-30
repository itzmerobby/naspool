using Microsoft.Extensions.DependencyInjection;
using NasPool.Blobs;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.Cli;

/// <summary>Accepts commands from the naspool client over a local socket.</summary>
public sealed class ControlModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<CommandRegistry>();
        builder.Services.AddHostedService<ControlServer>();
    }

    public void ConfigureApplication(ModularWebApplication app) { }
}
