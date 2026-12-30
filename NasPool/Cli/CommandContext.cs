using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace NasPool.Cli;

/// <summary>Mutable argument list and services for one command invocation.</summary>
public sealed class CommandContext(string[] args, IServiceProvider services)
{
    private readonly List<string> _args = [.. args];

    public IReadOnlyList<string> Arguments => _args;
    public IServiceProvider Services { get; } = services;

    public string? Option(string name)
    {
        var i = _args.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= _args.Count) throw new ArgumentException($"{name} needs a value");
        var v = _args[i + 1];
        _args.RemoveRange(i, 2);
        return v;
    }

    public bool Flag(string name) => _args.Remove(name);

    public string At(int index, string message) =>
        _args.ElementAtOrDefault(index) ?? throw new ArgumentException(message);
}

public interface ICliCommand
{
    Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct);
}

/// <summary>Resolved lazily so the matched command alone pulls its services from DI.</summary>
public sealed class CommandRegistry
{
    private readonly List<(Func<IReadOnlyList<string>, bool> Matches, Func<IServiceProvider, ICliCommand> Factory)> _commands = [];

    public CommandRegistry Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>(
        Func<IReadOnlyList<string>, bool> matches)
        where TCommand : class, ICliCommand
    {
        _commands.Add((matches, static services => ActivatorUtilities.CreateInstance<TCommand>(services)));
        return this;
    }

    public ICliCommand? Resolve(IReadOnlyList<string> args, IServiceProvider services)
    {
        foreach (var (matches, factory) in _commands)
            if (matches(args)) return factory(services);
        return null;
    }
}

public static class CliHelp
{
    public const string Text = """
        naspool [--config naspool.json] <command>

          serve                                  start the network file server
          device add <folder> [--label L] [--class large|normal|auto]
          device list                            show devices, online state and usage
          device remove <label|id>               move its files elsewhere, then forget it
          rebalance [--dry-run]                  fix large/normal placement and even out devices
          locate <path>                          which device holds a file
          verify                                 check every file exists with the right size
          gc [--delete]                          list (or delete) orphaned data older than 1 day
          backup                                 copy the catalog onto all devices now
          restore <device-folder> [--force]      recover the catalog from a device
        """;
}

public static class CommandLine
{
    public static (string ConfigPath, string[] Args) SplitConfig(string[] args)
    {
        var list = args.ToList();
        var i = list.IndexOf("--config");
        if (i < 0) return ("naspool.json", args);
        if (i + 1 >= list.Count) throw new ArgumentException("--config needs a value");
        var path = list[i + 1];
        list.RemoveRange(i, 2);
        return (path, [.. list]);
    }
}
