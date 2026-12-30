using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NasPool.Data;
using NasPool.Core;
using NasPool.Devices;
using Pantheon;

namespace NasPool.Blobs;

/// <summary>Registers blob operations, rebalancing, verification, and catalog backups.</summary>
public sealed class StorageModule : IModule<IApplication, IApplicationBuilder<IApplication>>
{
    public Type[] Dependencies => [typeof(ConfigModule), typeof(CatalogModule), typeof(DevicePoolModule)];

    public void ConfigureBuilder(IApplicationBuilder<IApplication> builder) =>
        builder.Services.AddSingleton<Storage>();

    public void ConfigureApplication(IApplication app) { }
}
