using System.Text.Json;
using NasPool.Blobs;
using NasPool.Cli;
using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using NasPool.WebDav;
using Pantheon;
using Pantheon.Common;

try
{
    var (configPath, cmdArgs) = CommandLine.SplitConfig(args);
    var config = Config.Load(configPath);

    var builder = new CommandBuilder(cmdArgs);
    var application = new ModularApplication<CommandApplication, CommandBuilder>(builder);

    application.AddModule(new ConfigModule(config))
               .AddModule(ModuleSetup.CreateLoggingModule(config))
               .AddModule(ModuleSetup.CreateDatabaseModule(config))
               .AddModule<CatalogModule>()
               .AddModule<DevicePoolModule>()
               .AddModule<StorageModule>()
               .AddModule<RestoreCommandsModule>()
               .AddModule<DeviceCommandsModule>()
               .AddModule<PoolCommandsModule>()
               .AddModule(new ServeCommandsModule(config));

    await application.RunAsync();
    return builder.ExitCode.Value;
}
catch (Exception e) when (Unwrap(e) is ArgumentException or FormatException or PoolException
                                                or IOException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine("Error: " + Unwrap(e).Message);
    return 1;
}

// Pantheon wraps exceptions at each composition phase, so peel every layer.
static Exception Unwrap(Exception e)
{
    while (e is PantheonPackageException { InnerException: { } inner }) e = inner;
    return e;
}
