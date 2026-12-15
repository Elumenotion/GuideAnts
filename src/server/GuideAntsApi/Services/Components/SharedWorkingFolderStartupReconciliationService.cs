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
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Shared working folder startup reconciliation failed; link state will be retried on the next reconcile trigger");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
