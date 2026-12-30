using System.Text.Json;
using Microsoft.Extensions.Logging;
using NasPool.Blobs;
using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using Microsoft.Extensions.DependencyInjection;
using Pantheon;
using Pantheon.AspNet;

namespace NasPool.Cli;

public sealed class DeviceCommandsModule : IModule<ModularWebApplication, ModularWebApplicationBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule), typeof(ControlModule)];

    public void ConfigureBuilder(ModularWebApplicationBuilder builder) { }

    public void ConfigureApplication(ModularWebApplication app) =>
        app.Services.GetRequiredService<CommandRegistry>()
        .Add<DeviceAddCommand>(a => a.Count >= 2 && a[0] == "device" && a[1] == "add")
        .Add<DeviceListCommand>(a => a.Count >= 2 && a[0] == "device" && a[1] == "list")
        .Add<DeviceRemoveCommand>(a => a.Count >= 2 && a[0] == "device" && a[1] == "remove");
}

internal static class DeviceLookup
{
    public static Device Find(Catalog catalog, string key) =>
        catalog.Devices().Where(d => d.Label == key || d.Id.StartsWith(key)).ToList() is [var one]
            ? one : throw new ArgumentException($"No single device matches '{key}'");
}

public sealed class DeviceAddCommand(
    Catalog catalog, DevicePool pool, Storage storage, ILogger<DeviceAddCommand> logger) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var label = ctx.Option("--label");
        var cls = ctx.Option("--class");
        if (cls is not (null or "large" or "normal" or "auto"))
            throw new ArgumentException("--class is large, normal or auto");
        var root = Path.TrimEndingDirectorySeparator(ctx.FullPath(ctx.At(2, "Which folder?")));
        if (!Directory.Exists(root)) throw new ArgumentException($"{root} does not exist");

        var marker = DevicePool.ReadMarker(root);
        var known = marker == null ? null : catalog.Devices().FirstOrDefault(d => d.Id == marker.Id);
        if (known != null && pool.Online(force: true).TryGetValue(known.Id, out var other) && other != root)
            throw new ArgumentException($"This id is already online at {other}. Cloned disk? Delete {DevicePool.MarkerPath(root)} to give it a new id.");

        if (marker == null)
        {
            if (File.Exists(DevicePool.MarkerPath(root))) throw new ArgumentException("Identity file exists but is unreadable");
            marker = new Marker(Guid.NewGuid().ToString(), label ?? $"disk{catalog.Devices().Count + 1}", DateTime.UtcNow);
            Directory.CreateDirectory(Path.Combine(root, DevicePool.Folder));
            File.WriteAllText(DevicePool.MarkerPath(root), JsonSerializer.Serialize(marker, MarkerJsonContext.Default.Marker));
        }

        var name = label ?? known?.Label ?? marker.Label;
        if (catalog.Devices().Any(d => d.Label == name && d.Id != marker.Id))
            throw new ArgumentException($"Label '{name}' is taken, use --label");
        var over = cls switch { null => known?.ClassOverride, "auto" => null, _ => cls };
        var device = new Device(marker.Id, name, DevicePool.Drive(root).TotalSize, over, root, "active");

        catalog.SaveDevice(device);
        storage.BackupCatalog();
        logger.LogInformation("Added device {Label} ({Id}) at {Root}, {SizeGB:0.#} GB, class {Class}",
            name, marker.Id, root, device.SizeBytes / 1e9, pool.IsLarge(device) ? "large" : "normal");
        ctx.Print($"Added {name} ({marker.Id}) at {root}: {device.SizeBytes / 1e9:0.#} GB, class {(pool.IsLarge(device) ? "large" : "normal")}. Run 'rebalance' to spread existing files onto it.");
        return Task.FromResult(0);
    }
}

public sealed class DeviceListCommand(Catalog catalog, DevicePool pool) : ICliCommand
{
    public Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var online = pool.Online(force: true);
        foreach (var d in catalog.Devices())
        {
            var files = catalog.Files(d.Id);
            var where = online.TryGetValue(d.Id, out var r) ? $"online at {r}, {Format.Size(pool.FreeFor(r))} usable" : "OFFLINE";
            ctx.Print($"{d.Label,-12} {d.Id[..8]}  {d.State,-8} {(pool.IsLarge(d) ? "large" : "normal"),-6} {d.SizeBytes / 1e9,7:0.#} GB  {files.Count} files, {Format.Size(files.Sum(f => f.Size))}  {where}");
        }
        return Task.FromResult(0);
    }
}

public sealed class DeviceRemoveCommand(
    Catalog catalog, Storage storage, ILogger<DeviceRemoveCommand> logger) : ICliCommand
{
    public async Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        var d = DeviceLookup.Find(catalog, ctx.At(2, "Which device?"));
        logger.LogInformation("Draining device {Label} ({Id})", d.Label, d.Id[..8]);
        catalog.SaveDevice(d with { State = "draining" }); // no new files go here from now on
        await storage.Rebalance(false, ctx.Print, ct);
        var left = catalog.Files(d.Id).Count;
        if (left > 0)
        {
            ctx.Print($"{left} files remain on {d.Label}. It stays 'draining'; fix the cause and run this again.");
            return 2;
        }
        catalog.DeleteDevice(d.Id);
        storage.BackupCatalog();
        logger.LogInformation("Removed device {Label} ({Id}); safe to unplug", d.Label, d.Id[..8]);
        ctx.Print($"Removed {d.Label}. It is safe to unplug.");
        return 0;
    }
}
