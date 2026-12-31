using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using NasPool.Blobs;
using NasPool.Internal;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.WebDav;

/// <summary>Composes the WebDAV server from Pantheon modules.</summary>
public static class ModularServer
{
    public static ModularApplication<ModularWebApplication, ModularWebApplicationBuilder> Create(Config config)
    {
        var application = new ModularApplication<ModularWebApplication, ModularWebApplicationBuilder>(
            ModularWebApplication.CreateSlimBuilder());

        application.AddModule(new ConfigModule(config))
                   .AddModule(ModuleSetup.CreateLoggingModule(config))
                   .AddModule(ModuleSetup.CreateDatabaseModule(config))
                   .AddModule<CatalogModule>()
                   .AddModule<DevicePoolModule>()
                   .AddModule<StorageModule>()
                   .AddModule(new RequestLoggingModule())
                   .AddModule<InternalDaemonServicesModule>()
                   .AddModule(new BasicAuthModule(config))
                   .AddModule(new WebDavModule(config))
                   .AddModule<CatalogBackupModule>();
        return application;
    }
}
