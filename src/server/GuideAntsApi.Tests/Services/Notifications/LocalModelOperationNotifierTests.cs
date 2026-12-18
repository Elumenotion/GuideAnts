using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Notifications;
using GuideAntsApi.Tests.TestUtils;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class LocalModelOperationNotifierTests
{
    private TestDbContextFactory _factory = null!;
    private RecordingNotificationRecorder _recorder = null!;

    [TestInitialize]
    public void Init()
    {
        _factory = TestDbContextFactory.FromInMemory($"lmn-{Guid.NewGuid():N}");
        _recorder = new RecordingNotificationRecorder();
    }

    private async Task SeedAsync(string status, DateTime completedUtc, Guid? starter, string kind = "curatedInstall",
        string? error = null)
    {
        await using var db = _factory.CreateDbContext();
        db.LocalModelOperations.Add(new LocalModelOperation
        {
            OperationKind = kind, ModelId = "qwen3-8b", Status = status, CompletedUtc = completedUtc,
            UpdatedUtc = completedUtc, RowVersion = [1], StartedByUserId = starter, ErrorMessage = error
        });
        await db.SaveChangesAsync();
    }

    private async Task<DateTime> RunAsync(DateTime since)
    {
        await using var db = _factory.CreateDbContext();
        return await new LocalModelOperationNotifier(db, _recorder).NotifyFinishedSinceAsync(since);
    }

    [TestMethod]
    public async Task FailedOperationAfterWatermark_RecordsSystemFailureWithStarter()
    {
        var u = Guid.NewGuid();
        var since = DateTime.UtcNow.AddMinutes(-5);
        await SeedAsync("failed", DateTime.UtcNow, u, error: "disk full");

        await RunAsync(since);

        var f = _recorder.SystemFailures.Single();
        f.Title.Should().Be("Install of qwen3-8b failed");
        f.Error.Should().Be("disk full");
        f.StartedByUserId.Should().Be(u);
        f.SubjectKey.Should().Be(NotificationSubjects.LocalModel("qwen3-8b"));
        f.Link!.SettingsTab.Should().Be("models-runtime");
    }

    [TestMethod]
    public async Task CompletedOperation_MarksFixedAndRecordsCompletion()
    {
        var u = Guid.NewGuid();
        await SeedAsync("completed", DateTime.UtcNow, u, kind: "changeQuant");

        await RunAsync(DateTime.UtcNow.AddMinutes(-5));

        _recorder.Fixed.Single().SubjectKey.Should().Be(NotificationSubjects.LocalModel("qwen3-8b"));
        _recorder.Fixed.Single().Kinds.Should().Equal(NotificationWorkKind.LocalModelOperation);
        var c = _recorder.Completions.Single();
        c.Title.Should().Be("Quantization change of qwen3-8b finished");
        c.RecipientUserId.Should().Be(u);
    }

    [TestMethod]
    public async Task CompletedOperationWithoutStarter_MarksFixedOnly()
    {
        await SeedAsync("completed", DateTime.UtcNow, null);
        await RunAsync(DateTime.UtcNow.AddMinutes(-5));
        _recorder.Fixed.Should().HaveCount(1);
        _recorder.Completions.Should().BeEmpty();
    }

    [TestMethod]
    public async Task OperationBeforeWatermark_IsIgnored()
    {
        await SeedAsync("failed", DateTime.UtcNow.AddHours(-1), Guid.NewGuid());
        await SeedAsync("completed", DateTime.UtcNow.AddHours(-1), Guid.NewGuid());

        await RunAsync(DateTime.UtcNow);

        _recorder.SystemFailures.Should().BeEmpty();
        _recorder.Completions.Should().BeEmpty();
        _recorder.Fixed.Should().BeEmpty();
    }

    [TestMethod]
    public async Task MixedRows_OnlyNewTerminalOnesAreAnnounced()
    {
        var since = DateTime.UtcNow.AddMinutes(-10);
        var old = since.AddMinutes(-30);
        var recent = since.AddMinutes(5);
        await SeedAsync("failed", old, null);
        await SeedAsync("completed", old, null);
        await SeedAsync("failed", recent, null, error: "new failure");
        await SeedAsync("completed", recent, null);
        await using (var db = _factory.CreateDbContext())
        {
            // null CompletedUtc: falls back to UpdatedUtc, one old and one new.
            db.LocalModelOperations.Add(new LocalModelOperation { OperationKind = "repair", ModelId = "old-null", Status = "failed", CompletedUtc = null, UpdatedUtc = old, RowVersion = [1] });
            db.LocalModelOperations.Add(new LocalModelOperation { OperationKind = "repair", ModelId = "new-null", Status = "failed", CompletedUtc = null, UpdatedUtc = recent, RowVersion = [1] });
            db.LocalModelOperations.Add(new LocalModelOperation { OperationKind = "repair", ModelId = "running", Status = "running", UpdatedUtc = recent, RowVersion = [1] });
            await db.SaveChangesAsync();
        }

        await RunAsync(since);

        _recorder.SystemFailures.Select(f => f.Title).Should()
            .BeEquivalentTo("Install of qwen3-8b failed", "Repair of new-null failed");
        _recorder.Fixed.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task ReturnsNewestCompletedUtc()
    {
        var older = DateTime.UtcNow.AddMinutes(-2);
        var newer = DateTime.UtcNow.AddMinutes(-1);
        await SeedAsync("failed", older, null);
        await SeedAsync("completed", newer, null);

        var result = await RunAsync(DateTime.UtcNow.AddMinutes(-10));

        result.Should().Be(newer);
    }

    [TestMethod]
    public async Task NothingNew_ReturnsSince()
    {
        var since = DateTime.UtcNow;
        (await RunAsync(since)).Should().Be(since);
    }
}
