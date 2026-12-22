using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GuideAntsApi.Tests.DataModel;

[TestClass]
public sealed class TeamModelShapeTests
{
    private static IModel BuildModel()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"team-shape-{Guid.NewGuid():N}");
        using var db = new ApplicationDbContext(options);
        return db.Model;
    }

    [TestMethod]
    public void Assistants_have_filtered_unique_OwnerTeamId_Name_index_and_no_global_Name_index()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(Assistant))!;

        var indexes = entity.GetIndexes().ToList();
        var scoped = indexes.SingleOrDefault(i =>
            i.IsUnique
            && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OwnerTeamId", "Name" }));
        scoped.Should().NotBeNull("the (OwnerTeamId, Name) unique index must exist");
        scoped!.GetFilter().Should().Contain("OwnerTeamId");

        indexes.Should().NotContain(i =>
            i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "Name" }),
            "the global unique Assistants.Name index must be dropped");

        indexes.Should().Contain(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OwnerTeamId", "Kind" }),
            "the (OwnerTeamId, Kind) index must exist");
    }

    [TestMethod]
    public void Assistant_OwnerTeamId_fk_is_Restrict()
    {
        var model = BuildModel();
        var fk = model.FindEntityType(typeof(Assistant))!.GetForeignKeys()
            .Single(f => f.Properties.Single().Name == "OwnerTeamId");
        fk.DeleteBehavior.Should().Be(DeleteBehavior.Restrict);
        fk.PrincipalEntityType.ClrType.Should().Be(typeof(Team));
    }

    [TestMethod]
    public void TeamMembership_has_composite_key_and_ProjectUserRole_has_unique_ProjectId_UserId()
    {
        var model = BuildModel();

        model.FindEntityType(typeof(TeamMembership))!.FindPrimaryKey()!
            .Properties.Select(p => p.Name).Should().Equal("TeamId", "UserId");

        var pur = model.FindEntityType(typeof(ProjectUserRole))!;
        pur.GetIndexes().Should().Contain(i =>
            i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProjectId", "UserId" }));

        pur.GetForeignKeys().Single(f => f.Properties.Single().Name == "ProjectId")
            .DeleteBehavior.Should().Be(DeleteBehavior.Cascade);
        pur.GetForeignKeys().Single(f => f.Properties.Single().Name == "UserId")
            .DeleteBehavior.Should().Be(DeleteBehavior.Cascade);
    }

    [TestMethod]
    public void Project_TeamId_fk_is_Restrict_and_Team_CreatedBy_fk_is_Restrict()
    {
        var model = BuildModel();

        model.FindEntityType(typeof(Project))!.GetForeignKeys()
            .Single(f => f.Properties.Single().Name == "TeamId")
            .DeleteBehavior.Should().Be(DeleteBehavior.Restrict);

        model.FindEntityType(typeof(Team))!.GetForeignKeys()
            .Single(f => f.Properties.Single().Name == "CreatedByUserId")
            .DeleteBehavior.Should().Be(DeleteBehavior.Restrict);
    }
}
