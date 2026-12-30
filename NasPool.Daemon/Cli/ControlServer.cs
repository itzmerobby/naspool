using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NasPool.Core;
using NasPool.Protocol;

namespace NasPool.Cli;

/// <summary>Runs client commands one at a time and streams their output back.</summary>
public sealed class ControlServer(
    CommandRegistry commands, IServiceProvider services, ILogger<ControlServer> logger) : BackgroundService
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private Socket? _listener;

    // Bind here rather than in ExecuteAsync, so a failure stops startup.
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var path = ControlSocket.Path;
        var endpoint = new UnixDomainSocketEndPoint(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                probe.Connect(endpoint);
                throw new IOException($"Another naspoold is already listening on {path}");
            }
            catch (SocketException) { File.Delete(path); } // left over from a crash
        }

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(endpoint);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                       UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
        _listener.Listen();
        logger.LogInformation("Accepting commands on {Socket}", path);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
                _ = Serve(await _listener!.AcceptAsync(stoppingToken), stoppingToken);
        }
        catch (OperationCanceledException) { }
    }

    private async Task Serve(Socket client, CancellationToken stopping)
    {
        using var socket = client;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        try
        {
            await using var stream = new NetworkStream(socket);
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { AutoFlush = true };

            var line = await reader.ReadLineAsync(cancel.Token);
            if (line is null) return;
            var request = JsonSerializer.Deserialize(line, ProtocolJson.Default.Request)!;

            void Send(Reply reply)
            {
                try { writer.WriteLine(JsonSerializer.Serialize(reply, ProtocolJson.Default.Reply)); }
                catch (IOException) { cancel.Cancel(); }
            }

            // The client sends nothing more, so the read ending means it has gone (Ctrl+C).
            var reading = reader.ReadLineAsync(cancel.Token).AsTask();
            _ = reading.ContinueWith(_ => { try { cancel.Cancel(); } catch (ObjectDisposedException) { } },
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

            var exit = 1;
            await _oneAtATime.WaitAsync(cancel.Token);
            try
            {
                logger.LogInformation("Command: {Command}", string.Join(' ', request.Args));
                var ctx = new CommandContext(request.Args, services, request.Cwd, text => Send(new Reply(Out: text)));
                if (commands.Resolve(ctx.Arguments, services) is { } command)
                    // Off the accept loop: most commands are synchronous.
                    exit = await Task.Run(() => command.ExecuteAsync(ctx, cancel.Token), cancel.Token);
                else
                    Send(new Reply(Error: "Unknown command. Run 'naspool help'."));
            }
            catch (Exception e) when (e is ArgumentException or FormatException or PoolException
                                         or IOException or UnauthorizedAccessException or JsonException)
            {
                Send(new Reply(Error: "Error: " + e.Message));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Command failed");
                Send(new Reply(Error: "Error: command failed, see the naspoold log."));
            }
            finally { _oneAtATime.Release(); }

            Send(new Reply(Exit: exit));
            await cancel.CancelAsync(); // ends the pending read before the stream closes
        }
        catch (OperationCanceledException) { logger.LogInformation("Command cancelled"); }
        catch (Exception e) when (e is IOException or JsonException)
        {
            logger.LogDebug(e, "Client connection failed");
        }
    }

    public override void Dispose()
    {
        _listener?.Dispose();
        base.Dispose();
    }
}
