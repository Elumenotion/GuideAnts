using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Tests.TestUtils;

internal sealed class RecordingNotificationRecorder : INotificationRecorder
{
    public List<FileFailure> FileFailures { get; } = [];
    public List<SystemFailure> SystemFailures { get; } = [];
    public List<Completion> Completions { get; } = [];
    public List<(string SubjectKey, NotificationWorkKind[] Kinds)> Fixed { get; } = [];

    public Task RecordFileFailureAsync(FileFailure failure, RecordOptions? options = null, CancellationToken ct = default)
    { FileFailures.Add(failure); return Task.CompletedTask; }

    public Task RecordSystemFailureAsync(SystemFailure failure, RecordOptions? options = null, CancellationToken ct = default)
    { SystemFailures.Add(failure); return Task.CompletedTask; }

    public Task RecordCompletionAsync(Completion completion, RecordOptions? options = null, CancellationToken ct = default)
    { Completions.Add(completion); return Task.CompletedTask; }

    public Task MarkFixedAsync(string subjectKey, IReadOnlyCollection<NotificationWorkKind> workKinds, CancellationToken ct = default)
    { Fixed.Add((subjectKey, workKinds.ToArray())); return Task.CompletedTask; }
}
