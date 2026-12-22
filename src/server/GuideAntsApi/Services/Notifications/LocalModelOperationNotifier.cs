using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.LlamaCpp.LocalModelOnboarding;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Notifications;

public interface ILocalModelOperationNotifier
{
    /// <summary>Returns the new watermark: max(sinceUtc, newest CompletedUtc ?? UpdatedUtc processed).</summary>
    Task<DateTime> NotifyFinishedSinceAsync(DateTime sinceUtc, CancellationToken ct = default);
}

/// <summary>Turns finished local-model operations into notifications.</summary>
public sealed class LocalModelOperationNotifier(ApplicationDbContext db, INotificationRecorder recorder)
    : ILocalModelOperationNotifier
{
    public async Task<DateTime> NotifyFinishedSinceAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        // The watermark is keyed on the completion timestamp; an operation committed late with a timestamp
        // equal to or older than the watermark is accepted as missed.
        var candidates = await db.LocalModelOperations.AsNoTracking()
            .Where(o => o.Status == LocalModelOperationStatuses.Completed || o.Status == LocalModelOperationStatuses.Failed)
            .Where(o => o.CompletedUtc > sinceUtc || (o.CompletedUtc == null && o.UpdatedUtc > sinceUtc))
            .ToListAsync(ct);

        var finished = candidates
            .Where(o => LocalModelOperationStatuses.IsTerminal(o.Status) && (o.CompletedUtc ?? o.UpdatedUtc) > sinceUtc)
            .OrderBy(o => o.CompletedUtc ?? o.UpdatedUtc)
            .ToList();

        var watermark = sinceUtc;
        foreach (var op in finished)
        {
            var finishedAt = op.CompletedUtc ?? op.UpdatedUtc;
            var modelKey = op.ModelId ?? op.RouterModelId ?? op.OperationId.ToString("N");
            var label = Label(op.OperationKind);
            var subject = NotificationSubjects.LocalModel(modelKey);

            if (string.Equals(op.Status, LocalModelOperationStatuses.Failed, StringComparison.OrdinalIgnoreCase))
            {
                await recorder.RecordSystemFailureAsync(new SystemFailure(
                    NotificationWorkKind.LocalModelOperation, subject,
                    $"{label} of {modelKey} failed",
                    op.ErrorMessage ?? op.ErrorCode ?? "The operation failed",
                    op.StartedByUserId,
                    new NotificationLink(NotificationLinkKinds.Settings, SettingsTab: NotificationSettingsTabs.ModelsRuntime)),
                    ct: ct);
            }
            else
            {
                await recorder.MarkFixedAsync(subject, [NotificationWorkKind.LocalModelOperation], ct);
                if (op.StartedByUserId is { } starter)
                {
                    await recorder.RecordCompletionAsync(new Completion(
                        NotificationWorkKind.LocalModelOperation, subject,
                        $"{label} of {modelKey} finished", starter,
                        new NotificationLink(NotificationLinkKinds.Settings, SettingsTab: NotificationSettingsTabs.ModelsRuntime)),
                        ct: ct);
                }
            }

            if (finishedAt > watermark) watermark = finishedAt;
        }
        return watermark;
    }

    private static string Label(string kind) => kind switch
    {
        "curatedInstall" or "customInstall" => "Install",
        "changeQuant" => "Quantization change",
        "repair" => "Repair",
        _ => "Model operation"
    };
}
