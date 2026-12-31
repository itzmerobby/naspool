using System.Diagnostics;
using NasPool.InternalServiceProtocol;
using NasPool.Sdk;

await using var client = await NasPoolClient.ConnectAsync();

// 1. Start the monitor BEFORE scanning, so nothing plugged in mid-scan is lost.
//    Events queue up in the pipe until the loop below reads them.
using var monitor = StartUdevadm("monitor", "--udev", "--property", "--subsystem-match=block");
var events = monitor.StandardOutput;

// Banner: two text lines and one empty line. Once read, the monitor is listening.
for (var i = 0; i < 3; i++)
    await events.ReadLineAsync();

// 2. Initial scan: one call that replaces the daemon's candidate list.
var initial = await ScanAsync();
await client.CallAsync<List<StorageCandidateEvent>, object>("internal.naspool-watcherd.initial", initial, default);
Console.WriteLine($"Initial scan: {initial.Count} candidate(s).");

// 3. Incremental events.
while (await ReadBlockAsync(events) is { } props)
{
    var action = props.GetValueOrDefault("ACTION", "");
    if (action is not ("add" or "remove")) continue;

    var candidate = ToCandidate(props, action);

    // Removals are not filtered: the device is gone and its properties may be incomplete.
    // The daemon should ignore names it doesn't know.
    if (action == "add" && !IsCandidate(candidate)) continue;

    await client.CallAsync<StorageCandidateEvent, object>("internal.naspool-watcherd.incremental", candidate, default);
}

static Process StartUdevadm(params string[] args)
{
    var info = new ProcessStartInfo("udevadm") { RedirectStandardOutput = true };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    return Process.Start(info) ?? throw new InvalidOperationException("Could not start udevadm.");
}

// Reads one blank-line-terminated block. Returns null at end of stream.
// Handles both formats: "KEY=VALUE" (monitor) and "E: KEY=VALUE" (export-db).
static async Task<Dictionary<string, string>?> ReadBlockAsync(StreamReader reader)
{
    var props = new Dictionary<string, string>();
    var readAny = false;

    while (await reader.ReadLineAsync() is { } line)
    {
        if (line.Length == 0) return props;
        readAny = true;

        if (line.StartsWith("E: ")) line = line[3..];
        else if (line.Length > 1 && line[1] == ':') continue; // P:, N:, S:, etc.

        var kv = line.Split('=', 2);
        if (kv.Length == 2) props[kv[0]] = kv[1];
    }

    return readAny ? props : null;
}

static async Task<List<StorageCandidateEvent>> ScanAsync()
{
    using var process = StartUdevadm("info", "--export-db");
    var found = new List<StorageCandidateEvent>();

    while (await ReadBlockAsync(process.StandardOutput) is { } props)
    {
        if (props.GetValueOrDefault("SUBSYSTEM") != "block") continue;

        var candidate = ToCandidate(props, "add");
        if (IsCandidate(candidate)) found.Add(candidate);
    }

    await process.WaitForExitAsync();
    // Never send a partial list: it would wipe good entries in the daemon.
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"udevadm info exited with {process.ExitCode}.");

    return found;
}

static StorageCandidateEvent ToCandidate(Dictionary<string, string> p, string action)
{
    var name = p.GetValueOrDefault("DEVNAME", "");

    return new StorageCandidateEvent
    {
        DeviceType = p.GetValueOrDefault("DEVTYPE", ""),
        DeviceName = name,
        Action = action,
        DiskSequence = long.TryParse(p.GetValueOrDefault("DISKSEQ"), out var seq) ? seq : -1,
        Bus = p.GetValueOrDefault("ID_BUS"),
        UsbSerial = p.GetValueOrDefault("ID_USB_SERIAL"),
        PartitionTableType = p.GetValueOrDefault("ID_PART_TABLE_TYPE"),
        DevLinks = p.GetValueOrDefault("DEVLINKS", "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
        FileSystemUuid = p.GetValueOrDefault("ID_FS_UUID"),
        FileSystemType = p.GetValueOrDefault("ID_FS_TYPE"),
        FileSystemUsage = p.GetValueOrDefault("ID_FS_USAGE"),
        DeviceSize = ReadSize(name),
        PartitionEntryUuid = p.GetValueOrDefault("ID_PART_ENTRY_UUID"),
        PartitionEntryType = p.GetValueOrDefault("ID_PART_ENTRY_TYPE"),
    };
}

// sysfs reports size in 512-byte sectors, whatever the real sector size is.
static ulong? ReadSize(string deviceName)
{
    var path = $"/sys/class/block/{Path.GetFileName(deviceName)}/size";
    try { return ulong.Parse(File.ReadAllText(path)) * 512; }
    catch (IOException) { return null; }
}

// EXT4 on a whole disk, or on a GPT "Linux filesystem data" partition.
static bool IsCandidate(StorageCandidateEvent c)
{
    if (c.FileSystemType != "ext4" || c.FileSystemUsage != "filesystem") return false;

    // Whole disk without a partition table.
    if (c.DeviceType == "disk") return string.IsNullOrEmpty(c.PartitionTableType);

    return c.PartitionTableType == "gpt"
        && c.PartitionEntryType == "0fc63daf-8483-4772-8e79-3d69d8477de4";
}
