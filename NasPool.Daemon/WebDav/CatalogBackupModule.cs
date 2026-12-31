using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NasPool.Blobs;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.WebDav;

/// <summary>Periodically copies the catalog onto every online device while serving.</summary>
public sealed class CatalogBackupModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<CatalogBackupService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<CatalogBackupService>());
    }

    public void ConfigureApplication(ModularWebApplication app) { }
}
