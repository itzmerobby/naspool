using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NasPool.Core;
using Pantheon;
using Pantheon.Data.Sqlite;

namespace NasPool.Data;

/// <summary>Registers the EF Core catalog, constructed lazily so restore can replace the DB first.</summary>
public sealed class CatalogModule : IModule<IApplication, IApplicationBuilder<IApplication>>
{
    public Type[] Dependencies => [typeof(ConfigModule), typeof(SqliteDatabaseModule<CatalogDbContext>)];

    public void ConfigureBuilder(IApplicationBuilder<IApplication> builder) =>
        builder.Services.AddSingleton(sp => new Catalog(
            sp.GetRequiredService<DbContextOptions<CatalogDbContext>>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Catalog>>()));

    public void ConfigureApplication(IApplication app) { }
}
