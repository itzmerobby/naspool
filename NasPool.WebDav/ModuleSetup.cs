using Microsoft.Extensions.Logging;
using NasPool.Core;
using NasPool.Data;
using Pantheon.Data.Sqlite;
using Pantheon.Logging;

namespace NasPool.WebDav;

/// <summary>Shared configuration for Pantheon's premade logging and SQLite modules.</summary>
public static class ModuleSetup
{
    public static LoggingModule CreateLoggingModule(Config config)
    {
        var level = Enum.TryParse<LogLevel>(config.LogLevel, ignoreCase: true, out var parsed)
            ? parsed : LogLevel.Information;
        var module = new LoggingModule();
        module.FluentConfiguration
             .SetMinimumLevel(level)
             .Configure(logging => logging
                 .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning)
                 .AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
                 .AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace));
        return module;
    }

    public static SqliteDatabaseModule<CatalogDbContext> CreateDatabaseModule(Config config)
    {
        var module = new SqliteDatabaseModule<CatalogDbContext>();
        module.FluentConfiguration
             .UseConnectionString(CatalogDbContext.ConnectionString(config.DatabasePath))
             .ConfigureOptions(options => options.EnableDetailedErrors());
        return module;
    }
}
