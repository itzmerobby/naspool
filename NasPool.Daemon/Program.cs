using System.CommandLine;
using System.Text.Json;
using NasPool;
using NasPool.Blobs;
using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using NasPool.Internal;
using NasPool.WebDav;
using Pantheon;
using Pantheon.AspNet;
using Pantheon.Common;

var configOption = new Option<string>("--config")
{
    Description = "Path to the config file",
    DefaultValueFactory = _ => "naspool.json",
    Recursive = true // also works on subcommands
};

var folderArgument = new Argument<string>("device-folder");
var forceOption = new Option<bool>("--force");

var root = new RootCommand("NasPool daemon");
root.Options.Add(configOption);

var restore = new Command("restore", "Restore from a device folder");
restore.Arguments.Add(folderArgument);
restore.Options.Add(forceOption);
root.Subcommands.Add(restore);

async Task<int> Serve(ParseResult parsed, CancellationToken cts)
{
    var config = Config.Load(parsed.GetValue(configOption)!);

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

    await application.RunAsync(cts);
    return 0;
}

root.SetAction(Serve);

restore.SetAction(parsed =>
{
    var config = Config.Load(parsed.GetValue(configOption)!);

    var restoreArgs = new List<string>();
    restoreArgs.Add(parsed.GetValue(folderArgument)!);
    if (parsed.GetValue(forceOption)) restoreArgs.Add("--force");

    return Restore.Run(config, restoreArgs.ToArray());
});

try
{
    var settings = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
    return await root.Parse(args).InvokeAsync(settings);
}
catch (Exception e) when (Unwrap(e) is ArgumentException or FormatException or PoolException
    or IOException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine("Error: " + Unwrap(e).Message);
    return 1;
}

static Exception Unwrap(Exception e)
{
    while (e is PantheonPackageException { InnerException: { } inner }) e = inner;
    return e;
}