namespace GuideAntsApi.Services.LlamaCpp;

using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.LlamaCpp.LocalModelOnboarding;
using GuideAntsApi.Services.Notifications;

/// <summary>
/// Reconciles in-flight local model operations on startup and periodically while
/// the API is alive. Client polling and one-shot background tasks are not sufficient
/// for long downloads: without a server-side sweep, a lost journal or abandoned UI
/// poller leaves a non-terminal row that permanently blocks the alias.
/// </summary>
public sealed class LocalModelStartupReconciliationService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LocalModelStartupReconciliationService> _logger;

    // Operations that finished before this process started are not announced.
    private DateTime _watermarkUtc = DateTime.UtcNow;

    public LocalModelStartupReconciliationService(
        IServiceScopeFactory scopeFactory,
        ILogger<LocalModelStartupReconciliationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _watermarkUtc = DateTime.UtcNow;

        try
        {
            await Task.Delay(InitialDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Local model in-flight operation reconciliation failed.");
                await RecordSweepFailureAsync(ex, stoppingToken).ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(SweepInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ReconcileOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var operationService = scope.ServiceProvider.GetRequiredService<ILocalModelOperationService>();
        await operationService.ReconcileInFlightOperationsAsync(cancellationToken).ConfigureAwait(false);

        var lifecycleOperationService = scope.ServiceProvider
            .GetRequiredService<ILocalModelLifecycleOperationService>();
        await lifecycleOperationService
            .ReconcileInFlightLifecycleOperationsAsync(cancellationToken)
            .ConfigureAwait(false);

        await NotifyAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
    }

    private async Task NotifyAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            var notifier = services.GetService<ILocalModelOperationNotifier>();
            if (notifier is not null)
            {
                _watermarkUtc = await notifier.NotifyFinishedSinceAsync(_watermarkUtc, cancellationToken).ConfigureAwait(false);
            }
            var recorder = services.GetService<INotificationRecorder>();
            if (recorder is not null)
            {
                await recorder.MarkFixedAsync(
                    NotificationSubjects.StartupCheck(NotificationStartupChecks.LocalModelSweep),
                    [NotificationWorkKind.StartupCheck], cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Local model notification sweep failed.");
        }
    }

    private async Task RecordSweepFailureAsync(Exception failure, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var recorder = scope.ServiceProvider.GetService<INotificationRecorder>();
            if (recorder is null) return;
            await recorder.RecordSystemFailureAsync(new SystemFailure(
                NotificationWorkKind.StartupCheck,
                NotificationSubjects.StartupCheck(NotificationStartupChecks.LocalModelSweep),
                "Local model check failed", failure.Message, null,
                new NotificationLink(NotificationLinkKinds.Settings, SettingsTab: NotificationSettingsTabs.ModelsRuntime)),
                ct: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record local model sweep failure notification.");
        }
    }
}
