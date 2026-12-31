using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pantheon;

namespace NasPool.Core;

/// <summary>Provides the loaded configuration to every module in either host.</summary>
public sealed class ConfigModule(Config config) : IModule<IApplication, IApplicationBuilder<IApplication>>
{
    public Type[] Dependencies => [];

    public void ConfigureBuilder(IApplicationBuilder<IApplication> builder) =>
        builder.Services.AddSingleton(config);

    public void ConfigureApplication(IApplication app) =>
        app.Services.GetRequiredService<ILogger<ConfigModule>>().LogInformation(
            "naspool {Host} starting: db={DbPath}, listen={Listen}, user={Username}, largeFile>={LargeFileMB}MB, largeDevice>={LargeDeviceGB}GB, spillover={AllowSpillover}, backupEvery={BackupMinutes}m, log={LogLevel}",
            app.GetType().Name, config.DatabasePath, config.Listen, config.Username,
            config.LargeFileMB, config.LargeDeviceGB, config.AllowSpillover, config.BackupMinutes, config.LogLevel);
}
