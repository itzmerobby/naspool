using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pantheon;

namespace NasPool.Cli;

public sealed class CommandArguments(string[] args)
{
    public string[] Value { get; } = args;
}

public sealed class CommandExitCode
{
    public int Value { get; set; }
}

/// <summary>Pantheon builder for the command-line host.</summary>
public sealed class CommandBuilder : IApplicationBuilder<CommandApplication>, IApplicationBuilder<IApplication>
{
    public IServiceCollection Services { get; } = new ServiceCollection();
    public CommandExitCode ExitCode { get; } = new();

    public CommandBuilder(string[] args)
    {
        Services.AddSingleton(new CommandArguments(args));
        Services.AddSingleton(ExitCode);
        Services.AddSingleton<CommandRegistry>();
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton<IHostEnvironment>(new CommandEnvironment());
        Services.AddSingleton<IHostApplicationLifetime>(new CommandLifetime());
    }

    public CommandApplication Build() => new(Services.BuildServiceProvider());

    IApplication IApplicationBuilder<IApplication>.Build() => Build();
}

/// <summary>A one-shot Pantheon application that dispatches a single CLI command.</summary>
public sealed class CommandApplication : IApplication
{
    private readonly CommandArguments _arguments;

    public CommandApplication(IServiceProvider services)
    {
        Services = services;
        _arguments = services.GetRequiredService<CommandArguments>();
    }

    public IServiceProvider Services { get; }
    public IConfiguration Configuration => Services.GetRequiredService<IConfiguration>();
    public IHostEnvironment Environment => Services.GetRequiredService<IHostEnvironment>();
    public IHostApplicationLifetime Lifetime => Services.GetRequiredService<IHostApplicationLifetime>();
    public ILogger Logger => Services.GetRequiredService<ILogger<CommandApplication>>();
    public CommandRegistry Commands => Services.GetRequiredService<CommandRegistry>();
    public CommandExitCode ExitCode => Services.GetRequiredService<CommandExitCode>();

    public void Run() => RunAsync().GetAwaiter().GetResult();

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var ctx = new CommandContext(_arguments.Value, Services);
        var command = Commands.Resolve(ctx.Arguments, Services);
        if (command is null)
        {
            Console.WriteLine(CliHelp.Text);
            ExitCode.Value = ctx.Arguments.Count == 0 ? 0 : 1;
            return;
        }
        ExitCode.Value = await command.ExecuteAsync(ctx, cancellationToken);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose() => (Services as IDisposable)?.Dispose();
    public ValueTask DisposeAsync() => Services is IAsyncDisposable async ? async.DisposeAsync() : ValueTask.CompletedTask;
}

internal sealed class CommandEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Production;
    public string ApplicationName { get; set; } = "naspool";
    public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

internal sealed class CommandLifetime : IHostApplicationLifetime
{
    private readonly CancellationTokenSource _started = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _stopped = new();

    public CancellationToken ApplicationStarted => _started.Token;
    public CancellationToken ApplicationStopping => _stopping.Token;
    public CancellationToken ApplicationStopped => _stopped.Token;

    public void StopApplication()
    {
        _stopping.Cancel();
        _stopped.Cancel();
    }
}
