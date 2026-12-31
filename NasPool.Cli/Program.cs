using System.Net.Sockets;
using NasPool.InternalServiceProtocol;
using NasPool.Sdk;

const string help = """
    naspool <command>

      device add <folder> [--label L] [--class large|normal|auto]
      device list                            show devices, online state and usage
      device remove <label|id>               move its files elsewhere, then forget it
      rebalance [--dry-run]                  fix large/normal placement and even out devices
      locate <path>                          which device holds a file
      verify                                 check every file exists with the right size
      gc [--delete]                          list (or delete) orphaned data older than 1 day
      backup                                 copy the catalog onto all devices now

    Commands are requests to naspoold, which must be running.
    """;

var list = args.ToList();
await using var client = await NasPoolClient.ConnectAsync();

try
{
    var label = Option("--label");
    var cls = Option("--class");
    var dryRun = list.Remove("--dry-run");
    var delete = list.Remove("--delete");

    switch (list)
    {
        case [] or ["help" or "--help" or "-h"]:
            Console.WriteLine(help);
            return 0;

        case ["device", "list"]:
            var devices = await client.CallAsync<object, DeviceInfo[]>("devices", new object());
            foreach (var d in devices)
                Console.WriteLine($"{d.Label,-12} {d.Id[..8]}  {d.State,-8} {d.Class,-6} {d.SizeBytes / 1e9,7:0.#} GB  " +
                    $"{d.Files} files, {Size(d.UsedBytes)}  " +
                    (d.OnlineAt is null ? "OFFLINE" : $"online at {d.OnlineAt}, {Size(d.FreeBytes ?? 0)} usable"));
            return 0;

        case ["device", "add", var folder]:
        {
            var add = new AddDevice(Path.GetFullPath(folder), label, cls);
            var d = await client.CallAsync<AddDevice, DeviceInfo>("devices.add", add);
            Console.WriteLine($"Added {d.Label} ({d.Id}) at {d.OnlineAt}: {d.SizeBytes / 1e9:0.#} GB, class {d.Class}. " +
                "Run 'rebalance' to spread existing files onto it.");
            return 0;
        }

        case ["device", "remove", var key]:
        {
            var r = await client.CallAsync<string, RemoveResult>("devices.remove", key);
            Print(r.Messages);
            Console.WriteLine(r.Removed
                ? $"Removed {r.Label}. It is safe to unplug."
                : $"{r.FilesLeft} files remain on {r.Label}. It stays 'draining'; fix the cause and run this again.");
            return r.Removed ? 0 : 2;
        }

        case ["rebalance"]:
        {
            var r = await client.CallAsync<Rebalance, RebalanceResult>("rebalance", new Rebalance(dryRun));
            Print(r.Messages);
            Console.WriteLine($"{(dryRun ? "Would move" : "Moved")} {r.Moved} files ({Size(r.Bytes)}), skipped {r.Skipped}.");
            return 0;
        }

        case ["locate", var path]:
        {
            var f = await client.CallAsync<string, FileLocation>("files.locate", path);
            Console.WriteLine($"{f.Device}: {f.BlobPath ?? "OFFLINE"}");
            return 0;
        }

        case ["verify"]:
        {
            var r = await client.CallAsync<object, VerifyResult>("verify", new object());
            Print(r.Messages);
            Console.WriteLine($"{r.Problems} problem(s).");
            return r.Problems == 0 ? 0 : 2;
        }

        case ["gc"]:
        {
            var r = await client.CallAsync<Collect, CollectResult>("gc", new Collect(delete));
            Print(r.Messages);
            Console.WriteLine($"{r.Count} orphaned files ({Size(r.Bytes)}){(r.Deleted ? " deleted" : "; add --delete to remove")}.");
            return 0;
        }

        case ["backup"]:
            await client.CallAsync<object, object>("backup", new object());
            Console.WriteLine("Catalog copied to all online devices.");
            return 0;

        default:
            Console.Error.WriteLine("Unknown command. Run 'naspool help'.");
            return 1;
    }
}
catch (Exception e) when (e is ArgumentException)
{
    Console.Error.WriteLine("Error: " + e.Message);
}
catch (SocketException s)
{
    Console.Error.WriteLine(s.SocketErrorCode == SocketError.AccessDenied
        ? $"Error: no permission to use {NasPoolClient.DefaultSocketPath}. Run with sudo."
        : $"Error: cannot reach naspoold at {NasPoolClient.DefaultSocketPath}. Is it running? (systemctl status naspool)");
}
catch (Exception e) when (e is IOException or HttpRequestException)
{
    Console.Error.WriteLine("Error: lost the connection to naspoold: " + e.Message);
}
catch (Exception e)
{
    Console.Error.WriteLine("Error: " + e.Message);
}
return 1;

string? Option(string name)
{
    var i = list.IndexOf(name);
    if (i < 0) return null;
    if (i + 1 >= list.Count) throw new ArgumentException($"{name} needs a value");
    var value = list[i + 1];
    list.RemoveRange(i, 2);
    return value;
}

static void Print(string[] messages)
{
    foreach (var m in messages) Console.WriteLine(m);
}

static string Size(long bytes) =>
    bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GiB" : $"{bytes / (double)(1L << 20):0.#} MiB";
