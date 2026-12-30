using NasPool.Blobs;
using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using Pantheon;

namespace NasPool.Cli;

public sealed class PoolCommandsModule : IModule<CommandApplication, CommandBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule)];

    public void ConfigureBuilder(CommandBuilder builder) { }

    public void ConfigureApplication(CommandApplication app) => app.Commands
        .Add<RebalanceCommand>(a => a.FirstOrDefault() == "rebalance")
        .Add<LocateCommand>(a => a.Count >= 2 && a[0] == "locate")
        .Add<VerifyCommand>(a => a.FirstOrDefault() == "verify")
        .Add<GarbageCollectCommand>(a => a.FirstOrDefault() == "gc")
        .Add<BackupCommand>(a => a.FirstOrDefault() == "backup");
}

public sealed class RebalanceCommand(Storage storage) : ICliCommand
{
    public async Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var dry = ctx.Flag("--dry-run");
        var (moved, bytes, skipped) = await storage.Rebalance(dry, Console.WriteLine, ct);
        if (!dry) storage.BackupCatalog();
        Console.WriteLine($"{(dry ? "Would move" : "Moved")} {moved} files ({Format.Size(bytes)}), skipped {skipped}.");
        return 0;
    }
}

public sealed class LocateCommand(Catalog catalog, DevicePool pool) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var e = catalog.Get("/" + ctx.At(1, "Which path?").Trim('/'));
        if (e is null or { IsDir: true }) throw new ArgumentException("No such file");
        var d = catalog.Devices().First(x => x.Id == e.DeviceId);
        Console.WriteLine(pool.RootOf(d.Id) is { } r ? $"{d.Label}: {DevicePool.BlobPath(r, e.Blob!)}" : $"{d.Label}: OFFLINE");
        return Task.FromResult(0);
    }
}

public sealed class VerifyCommand(Storage storage) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var problems = storage.Verify(Console.WriteLine);
        Console.WriteLine($"{problems} problem(s).");
        return Task.FromResult(problems == 0 ? 0 : 2);
    }
}

public sealed class GarbageCollectCommand(Storage storage) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var delete = ctx.Flag("--delete");
        var (count, bytes) = storage.CollectGarbage(delete, Console.WriteLine);
        Console.WriteLine($"{count} orphaned files ({Format.Size(bytes)}){(delete ? " deleted" : "; add --delete to remove")}.");
        return Task.FromResult(0);
    }
}

public sealed class BackupCommand(Storage storage) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        storage.BackupCatalog();
        Console.WriteLine("Catalog copied to all online devices.");
        return Task.FromResult(0);
    }
}
