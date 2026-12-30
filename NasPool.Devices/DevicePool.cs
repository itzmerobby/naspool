using System.Text.Json;
using Microsoft.Extensions.Logging;
using NasPool.Data;
using NasPool.Core;

namespace NasPool.Devices;

/// <summary>Finds devices by the identity file they carry, and picks where new data goes.</summary>
public sealed class DevicePool(Config config, Catalog catalog, ILogger<DevicePool> logger)
{
    public const string Folder = ".naspool";
    private readonly object _gate = new();
    private Dictionary<string, string> _online = [];
    private DateTime _scanned;
    private int _lastOnline = -1;

    public static string MarkerPath(string root) => Path.Combine(root, Folder, "device.id");
    public static string BlobPath(string root, string blob) => Path.Combine(root, Folder, "blobs", blob[..2], blob);
    public static string TempDir(string root) => Path.Combine(root, Folder, "tmp");

    public static Marker? ReadMarker(string root)
    {
        try
        {
            var file = MarkerPath(root);
            return File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllText(file), MarkerJsonContext.Default.Marker) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private IEnumerable<string> Candidates()
    {
        foreach (var d in catalog.Devices()) yield return d.LastPath;

        foreach (var p in config.ScanPaths)
        {
            if (!p.EndsWith("/*") && !p.EndsWith("\\*")) { yield return p; continue; }
            var dir = p[..^1];
            string[] subs;
            try { subs = Directory.Exists(dir) ? Directory.GetDirectories(dir) : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { subs = []; }
            foreach (var s in subs) yield return s;
        }

        // Every mounted volume / drive letter, so a disk that moved from E:\ to F:\ is still found.
        foreach (var d in DriveInfo.GetDrives()) yield return d.RootDirectory.FullName;
    }

    /// <summary>Device id to current root folder. Re-scanned at most every 5 seconds.</summary>
    public IReadOnlyDictionary<string, string> Online(bool force = false)
    {
        lock (_gate)
        {
            if (!force && DateTime.UtcNow - _scanned < TimeSpan.FromSeconds(5)) return _online;

            var known = catalog.Devices().Select(d => d.Id).ToHashSet();
            var found = new Dictionary<string, string>();
            var clashes = new HashSet<string>();
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

            foreach (var root in Candidates().Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(comparer))
            {
                var m = ReadMarker(root);
                if (m == null || !known.Contains(m.Id)) continue;
                if (!found.TryAdd(m.Id, root)) clashes.Add(m.Id);
            }

            foreach (var id in clashes)
            {
                logger.LogWarning("Device {Id} found in two places (cloned disk?). Ignoring it until one is removed", id[..8]);
                found.Remove(id);
            }

            foreach (var (id, root) in found) catalog.SetLastPath(id, root);
            var offline = known.Except(found.Keys).ToList();
            if (found.Count != _lastOnline)
                logger.LogInformation("Device scan: {Online}/{Known} online ({Offline} offline)",
                    found.Count, known.Count, offline.Count);
            else
                logger.LogDebug("Device scan: {Online}/{Known} online", found.Count, known.Count);
            logger.LogDebug("Online devices: {Devices}; offline: {Offline}",
                string.Join(", ", found.Select(kv => $"{kv.Key[..8]}={kv.Value}")),
                string.Join(", ", offline.Select(id => id[..8])));
            _lastOnline = found.Count;
            _online = found;
            _scanned = DateTime.UtcNow;
            return _online;
        }
    }

    /// <summary>Root of a device, but only if its marker is really there right now (it may have been unplugged).</summary>
    public string? RootOf(string deviceId)
    {
        if (Online().TryGetValue(deviceId, out var root) && ReadMarker(root)?.Id == deviceId) return root;
        return Online(force: true).GetValueOrDefault(deviceId);
    }

    public static DriveInfo Drive(string root) =>
        new(OperatingSystem.IsWindows() ? Path.GetPathRoot(root)! : root);

    public long FreeFor(string root) => Math.Max(0, Drive(root).AvailableFreeSpace - config.ReserveMB * 1024 * 1024);

    /// <summary>A "128 GB" drive shows a little less once formatted, hence the 5% allowance.</summary>
    public bool IsLarge(Device d) => d.ClassOverride is { } c
        ? c == "large"
        : d.SizeBytes >= config.LargeDeviceGB * 1_000_000_000L * 95 / 100;

    private bool HasRoom(Device d, long size) => RootOf(d.Id) is { } root && FreeFor(root) > size;

    /// <summary>
    /// Where a file of this class should go. An overwrite stays put if its device still qualifies;
    /// otherwise the next device in that class's round robin is used.
    /// </summary>
    public (Device Device, string Root) Choose(Entry? existing, bool large, long size, bool advance)
    {
        var active = catalog.Devices().Where(d => d.State == "active").ToList();

        var current = existing is { Size: > 0 } ? active.FirstOrDefault(d => d.Id == existing.DeviceId) : null;
        if (current != null && IsLarge(current) == large && HasRoom(current, size))
            return (current, RootOf(current.Id)!);

        var eligible = active.Where(d => IsLarge(d) == large && HasRoom(d, size)).ToList();
        if (eligible.Count == 0 && config.AllowSpillover)
        {
            eligible = active.Where(d => HasRoom(d, size)).ToList();
            if (eligible.Count > 0)
                logger.LogWarning("No {Rotation} device has room for {Size} bytes; spilling over to another class",
                    large ? "large" : "normal", size);
        }

        var rotation = large ? "large" : "normal";
        var next = catalog.TakeTurn(rotation, eligible, advance)
                   ?? throw new PoolException(507, $"No online {rotation} device has enough free space");
        logger.LogDebug("Placed {Rotation} ({Size} bytes) on {Label} ({Id})",
            rotation, size, next.Label, next.Id[..8]);
        return (next, RootOf(next.Id) ?? throw new PoolException(503, "Device went offline"));
    }
}
