using System.Net.Http.Json;
using System.Net.Sockets;
using NasPool.Protocol;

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

var json = ProtocolJson.Default;
var list = args.ToList();
using var api = new ApiClient();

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
            foreach (var d in await api.Send(HttpMethod.Get, "v1/devices", json.DeviceInfoArray))
                Console.WriteLine($"{d.Label,-12} {d.Id[..8]}  {d.State,-8} {d.Class,-6} {d.SizeBytes / 1e9,7:0.#} GB  " +
                    $"{d.Files} files, {Size(d.UsedBytes)}  " +
                    (d.OnlineAt is null ? "OFFLINE" : $"online at {d.OnlineAt}, {Size(d.FreeBytes ?? 0)} usable"));
            return 0;

        case ["device", "add", var folder]:
        {
            // Resolved here: a relative path means relative to where you typed it.
            var add = new AddDevice(Path.GetFullPath(folder), label, cls);
            var d = await api.Send(HttpMethod.Post, "v1/devices", json.DeviceInfo, JsonContent.Create(add, json.AddDevice));
            Console.WriteLine($"Added {d.Label} ({d.Id}) at {d.OnlineAt}: {d.SizeBytes / 1e9:0.#} GB, class {d.Class}. " +
                "Run 'rebalance' to spread existing files onto it.");
            return 0;
        }

        case ["device", "remove", var key]:
        {
            var r = await api.Send(HttpMethod.Delete, "v1/devices/" + Uri.EscapeDataString(key), json.RemoveResult);
            Print(r.Messages);
            Console.WriteLine(r.Removed
                ? $"Removed {r.Label}. It is safe to unplug."
                : $"{r.FilesLeft} files remain on {r.Label}. It stays 'draining'; fix the cause and run this again.");
            return r.Removed ? 0 : 2;
        }

        case ["rebalance"]:
        {
            var r = await api.Send(HttpMethod.Post, "v1/rebalance", json.RebalanceResult,
                JsonContent.Create(new Rebalance(dryRun), json.Rebalance));
            Print(r.Messages);
            Console.WriteLine($"{(dryRun ? "Would move" : "Moved")} {r.Moved} files ({Size(r.Bytes)}), skipped {r.Skipped}.");
            return 0;
        }

        case ["locate", var path]:
        {
            var f = await api.Send(HttpMethod.Get, "v1/files?path=" + Uri.EscapeDataString(path), json.FileLocation);
            Console.WriteLine($"{f.Device}: {f.BlobPath ?? "OFFLINE"}");
            return 0;
        }

        case ["verify"]:
        {
            var r = await api.Send(HttpMethod.Post, "v1/verify", json.VerifyResult);
            Print(r.Messages);
            Console.WriteLine($"{r.Problems} problem(s).");
            return r.Problems == 0 ? 0 : 2;
        }

        case ["gc"]:
        {
            var r = await api.Send(HttpMethod.Post, "v1/gc", json.CollectResult,
                JsonContent.Create(new Collect(delete), json.Collect));
            Print(r.Messages);
            Console.WriteLine($"{r.Count} orphaned files ({Size(r.Bytes)}){(r.Deleted ? " deleted" : "; add --delete to remove")}.");
            return 0;
        }

        case ["backup"]:
            (await api.Send(HttpMethod.Post, "v1/backup")).Dispose();
            Console.WriteLine("Catalog copied to all online devices.");
            return 0;

        default:
            Console.Error.WriteLine("Unknown command. Run 'naspool help'.");
            return 1;
    }
}
catch (Exception e) when (e is ApiException or ArgumentException)
{
    Console.Error.WriteLine("Error: " + e.Message);
}
catch (HttpRequestException e) when (e.GetBaseException() is SocketException s)
{
    Console.Error.WriteLine(s.SocketErrorCode == SocketError.AccessDenied
        ? $"Error: no permission to use {ControlSocket.Path}. Run with sudo."
        : $"Error: cannot reach naspoold at {ControlSocket.Path}. Is it running? (systemctl status naspool)");
}
catch (Exception e) when (e is HttpRequestException or IOException)
{
    Console.Error.WriteLine("Error: lost the connection to naspoold: " + e.Message);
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
