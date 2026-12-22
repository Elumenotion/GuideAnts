using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Services.Components;

/// <summary>
/// Runs shared working folder reconciliation once on API startup (plan §7.5/R12):
/// heals missing symlinks, marks LinkError for missing directories (with the E6
/// cross-mode assertion surfaced per link), skips notebooks whose root is absent
/// (B4), and never deletes a stray real directory occupying a leaf (G8, report-only).
/// </summary>
public sealed class SharedWorkingFolderStartupReconciliationService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SharedWorkingFolderStartupReconciliationService> _logger;

    public SharedWorkingFolderStartupReconciliationService(
        IServiceScopeFactory scopeFactory,
        ILogger<SharedWorkingFolderStartupReconciliationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting shared working folder reconciliation");

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<ISharedWorkingFolderService>();
            await service.ReconcileAllAsync(cancellationToken);
            _logger.LogInformation("Shared working folder startup reconciliation completed");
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
                "Shared working folder startup reconciliation failed; link state will be retried on the next reconcile trigger");
        }
    }

    private async Task NotifyAsync(IServiceProvider? services, Exception? failure, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = services is null ? _scopeFactory.CreateScope() : null;
            var recorder = (services ?? scope!.ServiceProvider).GetService<INotificationRecorder>();
            if (recorder is null) return;
            var subject = NotificationSubjects.StartupCheck(NotificationStartupChecks.SharedWorkingFolders);
            if (failure is null)
            {
                await recorder.MarkFixedAsync(subject, [NotificationWorkKind.StartupCheck], cancellationToken);
            }
            else
            {
                await recorder.RecordSystemFailureAsync(new SystemFailure(
                    NotificationWorkKind.StartupCheck, subject, "Shared working folder check failed at startup", failure.Message), ct: cancellationToken);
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
