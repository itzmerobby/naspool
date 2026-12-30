using Microsoft.Extensions.Logging;
using NasPool.Core;
using NasPool.Devices;
using Pantheon;

namespace NasPool.Cli;

/// <summary>Restore runs before the catalog module is resolved, so it can replace the DB.</summary>
public sealed class RestoreCommandsModule : IModule<CommandApplication, CommandBuilder>
{
    public Type[] Dependencies => [typeof(ConfigModule)];

    public void ConfigureBuilder(CommandBuilder builder) { }

    public void ConfigureApplication(CommandApplication app) =>
        app.Commands.Add<RestoreCommand>(a => a.FirstOrDefault() == "restore");
}

public sealed class RestoreCommand(Config config, ILogger<RestoreCommand> logger) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var force = ctx.Flag("--force");
        var from = Path.Combine(ctx.At(1, "Which device folder?"), DevicePool.Folder, "catalog.db");
        if (!File.Exists(from)) throw new ArgumentException($"No backup at {from}");
        if (File.Exists(config.DatabasePath) && !force)
            throw new ArgumentException("A catalog already exists. Stop the server and add --force to replace it.");
        Directory.CreateDirectory(Path.GetDirectoryName(config.DatabasePath)!);
        File.Delete(config.DatabasePath + "-wal");
        File.Delete(config.DatabasePath + "-shm");
        File.Copy(from, config.DatabasePath, overwrite: true);
        logger.LogInformation("Restored catalog from {Backup} to {DbPath}", from, config.DatabasePath);
        Console.WriteLine($"Restored from backup dated {File.GetLastWriteTime(from)}");
        return Task.FromResult(0);
    }
}
