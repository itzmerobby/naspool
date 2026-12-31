using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NasPool.Data;
using NasPool.Core;
using Pantheon;

namespace NasPool.Devices;

/// <summary>Registers device discovery and placement.</summary>
public sealed class DevicePoolModule : IModule<IApplication, IApplicationBuilder<IApplication>>
{
    public Type[] Dependencies => [typeof(ConfigModule), typeof(CatalogModule)];

    public void ConfigureBuilder(IApplicationBuilder<IApplication> builder)
    {
        builder.Services.AddSingleton<StorageCandidateStore>();
        builder.Services.AddSingleton<DevicePool>();
    }

    public void ConfigureApplication(IApplication app) { }
}
