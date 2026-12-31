using System.Net.Sockets;
using NasPool.Core;
using NasPool.Devices;
using NasPool.InternalServiceProtocol;
using NasPool.Sdk;

namespace NasPool;

/// <summary>Replaces the catalog from a device's backup. Runs in naspoold itself, with no server running.</summary>
public static class Restore
{
    public static int Run(Config config, string[] args)
    {
        var list = args.ToList();
        var force = list.Remove("--force");
        if (list.Count != 1) throw new ArgumentException("Usage: naspoold [--config file] restore <device-folder> [--force]");

        if (DaemonRunning()) throw new ArgumentException("naspoold is running. Stop it first.");
        var from = Path.Combine(list[0], DevicePool.Folder, "catalog.db");
        if (!File.Exists(from)) throw new ArgumentException($"No backup at {from}");
        if (File.Exists(config.DatabasePath) && !force)
            throw new ArgumentException("A catalog already exists. Add --force to replace it.");
        Directory.CreateDirectory(Path.GetDirectoryName(config.DatabasePath)!);
        File.Delete(config.DatabasePath + "-wal");
        File.Delete(config.DatabasePath + "-shm");
        File.Copy(from, config.DatabasePath, overwrite: true);
        Console.WriteLine($"Restored from backup dated {File.GetLastWriteTime(from)}");
        return 0;
    }

    private static bool DaemonRunning()
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(NasPoolClient.DefaultSocketPath));
            return true;
        }
        catch (SocketException) { return false; }
    }
}
