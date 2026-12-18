namespace GuideAntsApi.BackgroundJobs;

/// <summary>What a queued job was and how it ended.</summary>
public sealed record JobOutcome(Guid JobId, string JobType, string PayloadJson, string? ErrorMessage);

/// <summary>Sees every successful job and every final (non-retryable) job failure.</summary>
public interface IJobOutcomeObserver
{
    Task OnJobSucceededAsync(JobOutcome outcome, CancellationToken ct);
    Task OnJobFailedPermanentlyAsync(JobOutcome outcome, CancellationToken ct);
}
