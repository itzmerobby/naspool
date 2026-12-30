using System.Net.Sockets;
using System.Text.Json;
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

    Commands are carried out by naspoold, which must be running.
    """;

if (args is [] or ["help" or "--help" or "-h"])
{
    Console.WriteLine(help);
    return 0;
}

try
{
    using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    await socket.ConnectAsync(new UnixDomainSocketEndPoint(ControlSocket.Path));
    await using var stream = new NetworkStream(socket);
    using var reader = new StreamReader(stream);
    await using var writer = new StreamWriter(stream) { AutoFlush = true };

    var request = new Request(args, Environment.CurrentDirectory);
    await writer.WriteLineAsync(JsonSerializer.Serialize(request, ProtocolJson.Default.Request));

    while (await reader.ReadLineAsync() is { } line)
    {
        var reply = JsonSerializer.Deserialize(line, ProtocolJson.Default.Reply)!;
        if (reply.Out is not null) Console.WriteLine(reply.Out);
        if (reply.Error is not null) Console.Error.WriteLine(reply.Error);
        if (reply.Exit is { } code) return code;
    }
    Console.Error.WriteLine("Error: naspoold closed the connection before the command finished.");
}
catch (SocketException e)
{
    Console.Error.WriteLine(e.SocketErrorCode == SocketError.AccessDenied
        ? $"Error: no permission to use {ControlSocket.Path}. Run with sudo."
        : $"Error: cannot reach naspoold at {ControlSocket.Path}. Is it running? (systemctl status naspool)");
}
catch (IOException e)
{
    Console.Error.WriteLine("Error: lost the connection to naspoold: " + e.Message);
}
return 1;
