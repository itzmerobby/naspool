using Microsoft.Extensions.Logging;
using NasPool.Data;
using NasPool.Core;
using NasPool.Devices;

namespace NasPool.Blobs;

/// <summary>File operations: ties the catalog (names) to the devices (bytes).</summary>
public sealed class Storage(Config config, Catalog catalog, DevicePool pool, ILogger<Storage> logger)
{
    private static string NewId() => Guid.NewGuid().ToString("N");

    private static FileStream OpenBlob(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public FileStream OpenRead(Entry file)
    {
        var root = pool.RootOf(file.DeviceId!) ?? throw new PoolException(503, "The device holding this file is offline");
        var path = DevicePool.BlobPath(root, file.Blob!);
        if (!File.Exists(path))
        {
            logger.LogError("Missing blob for {Path} at {BlobPath}", file.Path, path);
            throw new PoolException(500, "Data is missing on the device");
        }
        logger.LogDebug("Reading {Path} ({Size} bytes) from {Root}", file.Path, file.Size, root);
        return OpenBlob(path);
    }

    /// <summary>Writes to a temp file, flushes to disk, renames into place. Returns (blob name, size).</summary>
    private static async Task<(string Blob, long Size)> WriteBlob(string root, Stream data, CancellationToken ct)
    {
        var blob = NewId();
        Directory.CreateDirectory(DevicePool.TempDir(root));
        var tmp = Path.Combine(DevicePool.TempDir(root), blob);
        try
        {
            long size;
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                await data.CopyToAsync(fs, 1 << 16, ct);
                fs.Flush(flushToDisk: true);
                size = fs.Length;
            }
            var final = DevicePool.BlobPath(root, blob);
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            File.Move(tmp, final);
            return (blob, size);
        }
        finally
        {
            File.Delete(tmp); // no-op after a successful move
        }
    }

    /// <summary>Creates or replaces a file. Returns true if it did not exist before.</summary>
    public async Task<bool> Put(string path, Stream data, long? expectedSize, CancellationToken ct)
    {
        // Fail fast before accepting a large upload.
        var existing = catalog.Get(path);
        if (existing is { IsDir: true }) throw new PoolException(405, "A folder has that name");
        if (catalog.Get(Catalog.Parent(path)) is not { IsDir: true }) throw new PoolException(409, "Parent folder does not exist");

        // Unknown size (chunked upload): start on large storage if there is any, and correct it afterwards.
        var large = expectedSize is { } n ? config.IsLargeFile(n) : catalog.Devices().Any(pool.IsLarge);
        // Empty files don't use up a turn: Windows creates an empty placeholder before sending the content.
        var (device, root) = pool.Choose(existing, large, expectedSize ?? 0, advance: expectedSize > 0);
        var (blob, size) = await WriteBlob(root, data, ct);
        try
        {
            var actual = config.IsLargeFile(size);
            if (actual != large)
            {
                var (target, targetRoot) = pool.Choose(existing, actual, size, advance: size > 0);
                if (target.Id != device.Id)
                {
                    string moved;
                    await using (var source = OpenBlob(DevicePool.BlobPath(root, blob)))
                        (moved, _) = await WriteBlob(targetRoot, source, ct);
                    File.Delete(DevicePool.BlobPath(root, blob));
                    logger.LogInformation("Relocated {Path} from {From} to {To} ({Size} bytes)",
                        path, device.Label, target.Label, size);
                    (device, root, blob) = (target, targetRoot, moved);
                }
            }
            else if (expectedSize == null && size > 0 && existing is not { Size: > 0 })
            {
                catalog.TakeTurn(large ? "large" : "normal", [device], advance: true);
            }

            var old = catalog.CommitFile(path, device.Id, blob, size);
            if (old != null) Discard(old);
            logger.LogInformation("Stored {Path} ({Size} bytes, {Class}) on {Label} blob={Blob}",
                path, size, actual ? "large" : "normal", device.Label, blob);
            return old == null;
        }
        catch
        {
            File.Delete(DevicePool.BlobPath(root, blob));
            throw;
        }
    }

    /// <summary>Best effort. Anything left behind (offline device) is collected later by "gc".</summary>
    public void Discard(params IEnumerable<Entry> entries)
    {
        foreach (var e in entries)
        {
            if (e.IsDir || pool.RootOf(e.DeviceId!) is not { } root) continue;
            try
            {
                var path = DevicePool.BlobPath(root, e.Blob!);
                File.Delete(path);
                logger.LogDebug("Discarded old blob {BlobPath}", path);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(x, "Could not discard blob for {Path}", e.Path);
            }
        }
    }

    public async Task<bool> Copy(string src, string dst, bool overwrite, bool recurse, CancellationToken ct)
    {
        var source = catalog.Get(src) ?? throw new PoolException(404, "Not found");
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) || dst == "/" || src == "/" ||
            dst.StartsWith(src + "/", StringComparison.OrdinalIgnoreCase) ||
            src.StartsWith(dst + "/", StringComparison.OrdinalIgnoreCase))
            throw new PoolException(403, "Source and destination overlap");
        if (catalog.Get(Catalog.Parent(dst)) is not { IsDir: true }) throw new PoolException(409, "Parent folder does not exist");

        var existed = catalog.Get(dst) != null;
        if (existed)
        {
            if (!overwrite) throw new PoolException(412, "Destination exists");
            Discard(catalog.Delete(dst));
        }
        await CopyTree(source, dst, recurse, ct);
        return !existed;
    }

    private async Task CopyTree(Entry source, string dst, bool recurse, CancellationToken ct)
    {
        if (!source.IsDir)
        {
            await using var data = OpenRead(source);
            await Put(dst, data, source.Size, ct);
            return;
        }
        catalog.CreateDirectory(dst);
        if (!recurse) return;
        foreach (var child in catalog.Children(source.Path))
            await CopyTree(child, dst + "/" + child.Name, true, ct);
    }

    /// <summary>
    /// Puts every file on the right class of device, empties draining devices,
    /// then evens out the file counts within each class.
    /// </summary>
    public async Task<(int Moved, long Bytes, int Skipped)> Rebalance(bool dryRun, Action<string> log, CancellationToken ct = default)
    {
        var devices = catalog.Devices();
        var online = pool.Online(force: true);
        var usable = devices.Where(d => d.State == "active" && online.ContainsKey(d.Id)).ToList();
        var free = usable.ToDictionary(d => d.Id, d => pool.FreeFor(online[d.Id]));
        var files = catalog.Files();
        logger.LogInformation("Rebalance {Mode}: {Files} files across {Devices} active devices",
            dryRun ? "(dry run)" : "", files.Count, usable.Count);
        var skipped = 0;
        foreach (var f in files.Where(f => !online.ContainsKey(f.DeviceId!))) { skipped++; log($"skip (source offline): {f.Path}"); }

        // Plan first: file path -> destination.
        var plan = new Dictionary<string, (Entry File, Device Target)>();
        foreach (var large in new[] { true, false })
        {
            var targets = usable.Where(d => pool.IsLarge(d) == large).ToList();
            if (targets.Count == 0 && config.AllowSpillover) targets = usable;
            var mine = files.Where(f => config.IsLargeFile(f.Size) == large && online.ContainsKey(f.DeviceId!)).ToList();
            var held = targets.ToDictionary(d => d.Id, d => mine.Where(f => f.DeviceId == d.Id).ToList());
            var misplaced = mine.Where(f => !held.ContainsKey(f.DeviceId!)).ToList();

            void Assign(Entry f, Device to)
            {
                plan[f.Path] = (f, to);
                held[to.Id].Add(f);
                free[to.Id] -= f.Size;
            }

            foreach (var f in misplaced)
            {
                var to = targets.Where(d => free[d.Id] > f.Size).MinBy(d => held[d.Id].Count);
                if (to != null) { Assign(f, to); continue; }
                // Only worth reporting if it has to leave; otherwise it waits until the right class has room.
                if (devices.First(d => d.Id == f.DeviceId).State != "active") { skipped++; log($"skip (no suitable device): {f.Path}"); }
            }

            while (targets.Count > 1)
            {
                var to = targets.MinBy(d => held[d.Id].Count)!;
                var from = targets.MaxBy(d => held[d.Id].Count)!;
                if (held[from.Id].Count - held[to.Id].Count <= 1) break;
                var f = held[from.Id].FirstOrDefault(x => x.DeviceId == from.Id && !plan.ContainsKey(x.Path) && x.Size < free[to.Id]);
                if (f == null) break;
                held[from.Id].Remove(f);
                free[from.Id] += f.Size;
                Assign(f, to);
            }
        }

        var moved = 0;
        long bytes = 0;
        foreach (var (f, target) in plan.Values)
        {
            log($"{f.Path}: {devices.First(d => d.Id == f.DeviceId).Label} -> {target.Label}");
            if (!dryRun)
            {
                try
                {
                    var root = online[target.Id];
                    string blob;
                    long size;
                    await using (var data = OpenRead(f)) (blob, size) = await WriteBlob(root, data, ct);
                    if (size != f.Size || !catalog.Relocate(f.Blob!, target.Id, blob))
                    {
                        File.Delete(DevicePool.BlobPath(root, blob));
                        skipped++;
                        log($"skip (changed or damaged): {f.Path}");
                        continue;
                    }
                    Discard(f);
                }
                catch (Exception e) when (e is IOException or PoolException or UnauthorizedAccessException)
                {
                    skipped++;
                    log($"skip ({e.Message}): {f.Path}");
                    continue;
                }
            }
            moved++;
            bytes += f.Size;
        }
        logger.LogInformation("Rebalance done: {Moved} files ({Bytes} bytes), {Skipped} skipped", moved, bytes, skipped);
        return (moved, bytes, skipped);
    }

    public int Verify(Action<string> log)
    {
        var problems = 0;
        var all = catalog.Files();
        foreach (var f in all)
        {
            var root = pool.RootOf(f.DeviceId!);
            var info = root == null ? null : new FileInfo(DevicePool.BlobPath(root, f.Blob!));
            var issue = info == null ? "device offline" : !info.Exists ? "missing" : info.Length != f.Size ? "wrong size" : null;
            if (issue != null)
            {
                problems++;
                logger.LogWarning("{Issue}: {Path} (blob {Blob})", issue, f.Path, f.Blob);
                log($"{issue}: {f.Path}");
            }
        }
        logger.LogInformation("Verify done: {Problems} problem(s) across {Files} files", problems, all.Count);
        return problems;
    }

    /// <summary>Removes blobs and temp files that nothing refers to and that are older than a day.</summary>
    public (int Count, long Bytes) CollectGarbage(bool delete, Action<string> log)
    {
        var referenced = catalog.Files().Select(f => f.Blob!).ToHashSet();
        var cutoff = DateTime.UtcNow.AddDays(-1);
        int count = 0;
        long bytes = 0;
        foreach (var root in pool.Online(force: true).Values)
        {
            foreach (var sub in new[] { "blobs", "tmp" })
            {
                var dir = new DirectoryInfo(Path.Combine(root, DevicePool.Folder, sub));
                if (!dir.Exists) continue;
                foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (referenced.Contains(file.Name) || file.LastWriteTimeUtc > cutoff) continue;
                    count++;
                    bytes += file.Length;
                    log(file.FullName);
                    logger.LogDebug("Orphan {File} ({Bytes} bytes)", file.FullName, file.Length);
                    if (delete) file.Delete();
                }
            }
        }
        logger.LogInformation("Garbage {Mode}: {Count} orphaned files ({Bytes} bytes)",
            delete ? "collected" : "scan", count, bytes);
        return (count, bytes);
    }

    /// <summary>Copies the catalog onto every online device, so losing the server's disk doesn't lose the file names.</summary>
    public void BackupCatalog()
    {
        foreach (var root in pool.Online(force: true).Values)
        {
            var target = Path.Combine(root, DevicePool.Folder, "catalog.db");
            try
            {
                catalog.BackupTo(target);
                logger.LogInformation("Catalog backup written to {Root}", root);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Catalog backup to {Root} failed", root);
            }
        }
    }
}
