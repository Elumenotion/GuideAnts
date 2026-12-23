using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.IntegrationTests.DatabaseBehavior;

/// <summary>Two first calls for the same user race on the primary key; the loser must reload and update, not throw.</summary>
[TestClass]
public sealed class NotificationUserStateRaceBehaviorTests
{
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private readonly Guid _userId = Guid.NewGuid();

    private sealed class RacingContext(DbContextOptions<ApplicationDbContext> options, Action<ApplicationDbContext> winner)
        : ApplicationDbContext(options)
    {
        private readonly DbContextOptions<ApplicationDbContext> _options = options;
        private bool _raced;
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (!_raced)
            {
                _raced = true;
                await using var other = new ApplicationDbContext(_options);
                winner(other);
                await other.SaveChangesAsync(cancellationToken);
            }
            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    [TestInitialize]
    public async Task TestInitialize()
    {
        var connectionString = await TestContainerManager.Instance.GetConnectionStringAsync();
        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(builder, TestContainerManager.Instance.Provider, connectionString,
            new DbProviderTuning(60, UseVectorSearch: true, ExplicitSingleQuery: true));
        _options = builder.Options;
    }

    [TestCleanup]
    public async Task TestCleanup()
    {
        await using var db = new ApplicationDbContext(_options);
        db.NotificationUserStates.RemoveRange(db.NotificationUserStates.Where(s => s.UserId == _userId));
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task MarkOpened_FirstInsertRace_DoesNotThrowAndKeepsOtherColumn()
    {
        var cleared = DateTime.UtcNow.AddHours(-1);
        await using var db = new RacingContext(_options, o =>
            o.NotificationUserStates.Add(new NotificationUserState { UserId = _userId, ClearedBeforeUtc = cleared }));
        var opened = await new NotificationQueryService(db).MarkOpenedAsync(_userId);

        await using var check = new ApplicationDbContext(_options);
        var row = await check.NotificationUserStates.SingleAsync(s => s.UserId == _userId);
        row.LastOpenedUtc.Should().BeCloseTo(opened, TimeSpan.FromSeconds(1));
        row.ClearedBeforeUtc.Should().BeCloseTo(cleared, TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task ClearAll_FirstInsertRace_DoesNotThrowAndKeepsOtherColumn()
    {
        var opened = DateTime.UtcNow.AddHours(-1);
        await using var db = new RacingContext(_options, o =>
            o.NotificationUserStates.Add(new NotificationUserState { UserId = _userId, LastOpenedUtc = opened }));
        await new NotificationQueryService(db).ClearAllAsync(_userId);

        await using var check = new ApplicationDbContext(_options);
        var row = await check.NotificationUserStates.SingleAsync(s => s.UserId == _userId);
        row.ClearedBeforeUtc.Should().NotBeNull();
        row.LastOpenedUtc.Should().BeCloseTo(opened, TimeSpan.FromSeconds(1));
    }
}
