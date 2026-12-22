using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class StartupCheckNotificationTests
{
    private static IServiceScopeFactory Scopes(RecordingNotificationRecorder recorder, Action<ServiceCollection> add)
    {
        var services = new ServiceCollection();
        services.AddSingleton<INotificationRecorder>(recorder);
        add(services);
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    [TestMethod]
    public async Task SharedWorkingFolderStartup_Throws_RecordsStartupFailure()
    {
        var recorder = new RecordingNotificationRecorder();
        var svc = new Mock<ISharedWorkingFolderService>();
        svc.Setup(s => s.ReconcileAllAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        var sut = new SharedWorkingFolderStartupReconciliationService(
            Scopes(recorder, s => s.AddSingleton(svc.Object)), NullLogger<SharedWorkingFolderStartupReconciliationService>.Instance);

        await sut.StartAsync(CancellationToken.None);

        var f = recorder.SystemFailures.Single();
        f.SubjectKey.Should().Be("startup:shared-working-folders");
        f.Title.Should().Be("Shared working folder check failed at startup");
        f.Error.Should().Be("boom");
    }

    [TestMethod]
    public async Task SharedWorkingFolderStartup_Succeeds_MarksFixed()
    {
        var recorder = new RecordingNotificationRecorder();
        var svc = new Mock<ISharedWorkingFolderService>();
        var sut = new SharedWorkingFolderStartupReconciliationService(
            Scopes(recorder, s => s.AddSingleton(svc.Object)), NullLogger<SharedWorkingFolderStartupReconciliationService>.Instance);

        await sut.StartAsync(CancellationToken.None);

        recorder.SystemFailures.Should().BeEmpty();
        recorder.Fixed.Single().SubjectKey.Should().Be("startup:shared-working-folders");
        recorder.Fixed.Single().Kinds.Should().Equal(GuideAntsApi.DataModel.Models.NotificationWorkKind.StartupCheck);
    }

    [TestMethod]
    public async Task HostFolderMountStartup_Throws_RecordsStartupFailure()
    {
        var recorder = new RecordingNotificationRecorder();
        var svc = new Mock<IHostFolderMountService>();
        svc.Setup(s => s.ReconcileAllMountsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        var sut = new HostFolderMountStartupReconciliationService(
            Scopes(recorder, s => s.AddSingleton(svc.Object)), NullLogger<HostFolderMountStartupReconciliationService>.Instance);

        await sut.StartAsync(CancellationToken.None);

        var f = recorder.SystemFailures.Single();
        f.SubjectKey.Should().Be("startup:host-folder-mounts");
        f.Title.Should().Be("Host folder mount check failed at startup");
    }

    [TestMethod]
    public async Task HostFolderMountStartup_Succeeds_MarksFixed()
    {
        var recorder = new RecordingNotificationRecorder();
        var svc = new Mock<IHostFolderMountService>();
        var sut = new HostFolderMountStartupReconciliationService(
            Scopes(recorder, s => s.AddSingleton(svc.Object)), NullLogger<HostFolderMountStartupReconciliationService>.Instance);

        await sut.StartAsync(CancellationToken.None);

        recorder.Fixed.Single().SubjectKey.Should().Be("startup:host-folder-mounts");
    }

    [TestMethod]
    public async Task HostFolderMountStartup_Cancelled_IsNotRecordedAsFailure()
    {
        var recorder = new RecordingNotificationRecorder();
        using var cts = new CancellationTokenSource();
        var svc = new Mock<IHostFolderMountService>();
        svc.Setup(s => s.ReconcileAllMountsAsync(It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        var sut = new HostFolderMountStartupReconciliationService(
            Scopes(recorder, s => s.AddSingleton(svc.Object)), NullLogger<HostFolderMountStartupReconciliationService>.Instance);

        Func<Task> act = () => sut.StartAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        recorder.SystemFailures.Should().BeEmpty();
    }

    [TestMethod]
    public async Task StartupService_WithoutRecorder_StillCompletes()
    {
        var svc = new Mock<IHostFolderMountService>();
        svc.Setup(s => s.ReconcileAllMountsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        var services = new ServiceCollection().AddSingleton(svc.Object).BuildServiceProvider();
        var sut = new HostFolderMountStartupReconciliationService(
            services.GetRequiredService<IServiceScopeFactory>(), NullLogger<HostFolderMountStartupReconciliationService>.Instance);

        await sut.StartAsync(CancellationToken.None);
    }
}
