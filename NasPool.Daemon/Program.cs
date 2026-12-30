using System.Text.Json;
using NasPool.Cli;
using NasPool.Core;
using NasPool.WebDav;
using Pantheon;

try
{
    var list = args.ToList();
    var configPath = "naspool.json";
    var i = list.IndexOf("--config");
    if (i >= 0)
    {
        if (i + 1 >= list.Count) throw new ArgumentException("--config needs a value");
        configPath = list[i + 1];
        list.RemoveRange(i, 2);
    }
    var config = Config.Load(configPath);

    switch (list)
    {
        case [] or ["serve"]:
            await ModularServer.Create(config).RunAsync();
            return 0;
        case ["restore", .. var rest]:
            return Restore.Run(config, [.. rest]);
        default:
            Console.Error.WriteLine("Usage: naspoold [--config file] [serve | restore <device-folder> [--force]]");
            return 1;
    }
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
