using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Services.Components;

/// <summary>
/// Runs host-folder mount reconciliation once on API startup. This is the authoritative
/// source of truth for symlink state; the post-restart helper callback is best-effort only.
/// </summary>
public sealed class HostFolderMountStartupReconciliationService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HostFolderMountStartupReconciliationService> _logger;

    public HostFolderMountStartupReconciliationService(
        IServiceScopeFactory scopeFactory,
        ILogger<HostFolderMountStartupReconciliationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting host folder mount reconciliation");

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var mountService = scope.ServiceProvider.GetRequiredService<IHostFolderMountService>();
            await mountService.ReconcileAllMountsAsync(cancellationToken);
            _logger.LogInformation("Host folder mount startup reconciliation completed");
            await NotifyAsync(scope.ServiceProvider, null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await NotifyAsync(null, ex, cancellationToken);
            _logger.LogError(
                ex,
                "Host folder mount startup reconciliation failed; symlink state will be retried on the next reconcile trigger");
        }
    }

    private async Task NotifyAsync(IServiceProvider? services, Exception? failure, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = services is null ? _scopeFactory.CreateScope() : null;
            var recorder = (services ?? scope!.ServiceProvider).GetService<INotificationRecorder>();
            if (recorder is null) return;
            var subject = NotificationSubjects.StartupCheck(NotificationStartupChecks.HostFolderMounts);
            if (failure is null)
            {
                await recorder.MarkFixedAsync(subject, [NotificationWorkKind.StartupCheck], cancellationToken);
            }
            else
            {
                await recorder.RecordSystemFailureAsync(new SystemFailure(
                    NotificationWorkKind.StartupCheck, subject, "Host folder mount check failed at startup", failure.Message), ct: cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record startup check notification.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
