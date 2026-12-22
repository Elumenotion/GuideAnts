using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.DataModel;

[TestClass]
public sealed class NotificationModelTests
{
    [TestMethod]
    public void NotificationItem_HasUniqueSubjectPerNotification_AndCascadesFromNotification()
    {
        using var db = new ApplicationDbContext(BackgroundJobTestHelpers.CreateInMemoryOptions($"n-model-{Guid.NewGuid():N}"));
        var item = db.Model.FindEntityType(typeof(NotificationItem))!;
        item.GetIndexes().Should().Contain(i => i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "NotificationId", "SubjectKey" }));
        item.GetForeignKeys().Single(fk => fk.PrincipalEntityType.ClrType == typeof(Notification))
            .DeleteBehavior.Should().Be(DeleteBehavior.Cascade);
        db.Model.FindEntityType(typeof(LocalModelOperation))!.FindProperty("StartedByUserId").Should().NotBeNull();
    }
}
