using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace NasPool.Cli;

/// <summary>Mutable argument list and services for one command invocation.</summary>
public sealed class CommandContext(string[] args, IServiceProvider services, string cwd, Action<string> print)
{
    private readonly List<string> _args = [.. args];

    public IReadOnlyList<string> Arguments => _args;
    public IServiceProvider Services { get; } = services;

    /// <summary>Sends a line of output back to the client.</summary>
    public Action<string> Print { get; } = print;

    /// <summary>Resolves a path against the folder the client ran the command from.</summary>
    public string FullPath(string path) => Path.GetFullPath(path, cwd);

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
