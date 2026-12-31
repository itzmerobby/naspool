using Microsoft.Extensions.Logging;
using NasPool.Blobs;
using NasPool.Core;
using NasPool.Data;
using NasPool.Devices;
using NasPool.InternalServiceProtocol;
using System.Text.Json;

namespace NasPool.Internal;

/// <summary>What the API can do. No HTTP in here: it takes and returns plain objects.</summary>
public sealed class PoolService(Catalog catalog, DevicePool pool, Storage storage, ILogger<PoolService> logger)
{
    public DeviceInfo[] Devices()
    {
        var online = pool.Online(force: true);
        return [.. catalog.Devices().Select(d => Describe(d, online.GetValueOrDefault(d.Id)))];
    }

    private DeviceInfo Describe(Device d, string? root)
    {
        var files = catalog.Files(d.Id);
        return new DeviceInfo(d.Id, d.Label, d.State, pool.IsLarge(d) ? "large" : "normal", d.SizeBytes,
            files.Count, files.Sum(f => f.Size), root, root is null ? null : pool.FreeFor(root));
    }

    public DeviceInfo AddDevice(AddDevice request)
    {
        var (path, label, cls) = request;
        if (cls is not (null or "large" or "normal" or "auto"))
            throw new ArgumentException("class is large, normal or auto");
        // The daemon's own working folder means nothing to the caller.
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("path must be an absolute folder path");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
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
            throw new ArgumentException($"Label '{name}' is taken, choose another");
        var over = cls switch { null => known?.ClassOverride, "auto" => null, _ => cls };
        var device = new Device(marker.Id, name, DevicePool.Drive(root).TotalSize, over, root, "active");

        catalog.SaveDevice(device);
        storage.BackupCatalog();
        logger.LogInformation("Added device {Label} ({Id}) at {Root}", name, marker.Id, root);
        return Describe(device, root);
    }

    public async Task<RemoveResult> RemoveDevice(string key, CancellationToken ct)
    {
        var d = catalog.Devices().Where(x => x.Label == key || x.Id.StartsWith(key)).ToList() is [var one]
            ? one : throw new PoolException(404, $"No single device matches '{key}'");
        var messages = new List<string>();

        logger.LogInformation("Draining device {Label} ({Id})", d.Label, d.Id[..8]);
        catalog.SaveDevice(d with { State = "draining" }); // no new files go here from now on
        await storage.Rebalance(false, messages.Add, ct);

        var left = catalog.Files(d.Id).Count;
        if (left == 0)
        {
            catalog.DeleteDevice(d.Id);
            storage.BackupCatalog();
            logger.LogInformation("Removed device {Label} ({Id}); safe to unplug", d.Label, d.Id[..8]);
        }
        return new RemoveResult(d.Label, left == 0, left, [.. messages]);
    }

    public async Task<RebalanceResult> Rebalance(Rebalance request, CancellationToken ct)
    {
        var messages = new List<string>();
        var (moved, bytes, skipped) = await storage.Rebalance(request.DryRun, messages.Add, ct);
        if (!request.DryRun) storage.BackupCatalog();
        return new RebalanceResult(moved, bytes, skipped, [.. messages]);
    }

    public FileLocation Locate(string path)
    {
        var e = catalog.Get("/" + path.Trim('/'));
        if (e is null or { IsDir: true }) throw new PoolException(404, "No such file");
        var d = catalog.Devices().First(x => x.Id == e.DeviceId);
        return new FileLocation(d.Label, pool.RootOf(d.Id) is { } root ? DevicePool.BlobPath(root, e.Blob!) : null);
    }

    public VerifyResult Verify()
    {
        var messages = new List<string>();
        var problems = storage.Verify(messages.Add);
        return new VerifyResult(problems, [.. messages]);
    }

    public CollectResult Collect(Collect request)
    {
        var messages = new List<string>();
        var (count, bytes) = storage.CollectGarbage(request.Delete, messages.Add);
        return new CollectResult(count, bytes, request.Delete, [.. messages]);
    }

    public void Backup() => storage.BackupCatalog();
}
