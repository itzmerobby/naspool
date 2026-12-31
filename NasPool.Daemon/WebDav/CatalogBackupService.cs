using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NasPool.Data;
using NasPool.Core;
using NasPool.Blobs;

namespace NasPool.WebDav;

public sealed class CatalogBackupService(
    Config config, Catalog catalog, Storage storage, ILogger<CatalogBackupService> logger) : IHostedService
{
    private CancellationTokenSource? _stop;
    private Task? _loop;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stop = new CancellationTokenSource();
        var stop = _stop.Token;
        var interval = TimeSpan.FromMinutes(Math.Max(1, config.BackupMinutes));
        logger.LogInformation("Catalog backup timer started (every {Interval}, revision {Revision})",
            interval, catalog.Revision());
        _loop = Task.Run(async () =>
        {
            long last = -1;
            using var timer = new PeriodicTimer(interval);
            try
            {
                while (await timer.WaitForNextTickAsync(stop))
                {
                    var now = catalog.Revision();
                    if (now == last)
                    {
                        logger.LogDebug("Catalog unchanged (revision {Revision}), skipping backup", now);
                        continue;
                    }
                    logger.LogDebug("Catalog changed to revision {Revision}, backing up", now);
                    storage.BackupCatalog();
                    last = now;
                }
            }
            catch (OperationCanceledException) { }
        }, stop);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stop is null) return;
        _stop.Cancel();
        if (_loop != null) await _loop;
        logger.LogInformation("Server stopping; writing final catalog backup");
        storage.BackupCatalog();
        _stop.Dispose();
        _stop = null;
    }
}
