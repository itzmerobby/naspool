using Microsoft.Extensions.DependencyInjection;
using NasPool.Blobs;
using NasPool.Data;
using NasPool.Devices;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.Internal;

public sealed class InternalDaemonServicesModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(CatalogModule), typeof(DevicePoolModule), typeof(StorageModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<PoolService>();
        builder.Services.AddHostedService<NasPoolSocketServer>();
    }

    public void ConfigureApplication(ModularWebApplication app)
    {
    }
}
