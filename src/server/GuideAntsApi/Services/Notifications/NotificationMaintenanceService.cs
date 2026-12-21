using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.Services.Notifications;

/// <summary>Runs the one-time upgrade backfill shortly after startup, then prunes notification history hourly.</summary>
public sealed class NotificationMaintenanceService(IServiceScopeFactory scopes, ILogger<NotificationMaintenanceService> logger)
    : BackgroundService
{
    internal static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            await RunSafelyAsync(async (sp, ct) => await sp.GetRequiredService<INotificationBackfill>().RunOnceAsync(ct), "backfill", stoppingToken);

            using var timer = new PeriodicTimer(PruneInterval);
            do
            {
                await RunSafelyAsync(async (sp, ct) => await sp.GetRequiredService<INotificationRetention>().PruneAsync(DateTime.UtcNow, ct),
                    "retention prune", stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunSafelyAsync(Func<IServiceProvider, CancellationToken, Task> work, string name, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await work(scope.ServiceProvider, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification {Step} failed", name);
        }
    }
}
