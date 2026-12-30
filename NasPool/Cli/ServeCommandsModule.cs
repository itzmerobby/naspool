using Microsoft.Extensions.DependencyInjection;
using NasPool.Blobs;
using NasPool.Core;
using NasPool.WebDav;
using Pantheon;

namespace NasPool.Cli;

public sealed class ServeCommandsModule(Config config) : IModule<CommandApplication, CommandBuilder>
{
    public Type[] Dependencies => [typeof(StorageModule)];

    public void ConfigureBuilder(CommandBuilder builder) => builder.Services.AddSingleton(this);

    public void ConfigureApplication(CommandApplication app) =>
        app.Commands.Add<ServeCommand>(a => a.FirstOrDefault() == "serve");

    internal Config Config { get; } = config;
}

public sealed class ServeCommand(ServeCommandsModule owner) : ICliCommand
{
    public async Task<int> ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        await ModularServer.Create(owner.Config).RunAsync(ct);
        return 0;
    }
}
