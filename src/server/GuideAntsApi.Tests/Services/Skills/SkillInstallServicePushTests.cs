using System.Text;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Guides.Skills;
using GuideAntsApi.Services.Skills;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.Skills;

/// <summary>
/// Push from the global surface to the guides that already have the skill (R4). Membership is by
/// skill name in any state - pinned install, forked copy, plain same-name local copy - and guides
/// without the skill are never written to.
/// </summary>
[TestClass]
public sealed class SkillInstallServicePushTests
{
    /// <summary>Publishes the fixture skill once and returns the publishing guide plus any number
    /// of target guides that start with no skills of their own.</summary>
    private static async Task<(DbContextOptions<ApplicationDbContext> Options, Guid SourceId, Guid[] Targets)>
        SeedPublishedAsync(string tag, int targetCount, AssistantKind kind = AssistantKind.Guide)
    {
        var options = SkillCatalogTestFixtures.NewOptions(tag);
        var (sourceId, _) = await SkillCatalogTestFixtures.SeedAssistantSkillAsync(options);
        var targets = new List<Guid>();
        await using (var db = new ApplicationDbContext(options))
        {
            for (var i = 0; i < targetCount; i++)
            {
                var id = Guid.NewGuid();
                db.Assistants.Add(new Assistant
                {
                    Id = id,
                    Name = $"Target {i}",
                    Kind = kind,
                    Created = DateTime.UtcNow,
                });
                targets.Add(id);
            }

            await db.SaveChangesAsync();
            await new SkillCatalogService(db).PublishFromAssistantAsync(sourceId, "html-craft");
        }

        return (options, sourceId, targets.ToArray());
    }

    private static async Task InstallAsync(DbContextOptions<ApplicationDbContext> options, Guid targetId)
    {
        await using var db = new ApplicationDbContext(options);
        await new SkillInstallService(db)
            .InstallAsync(targetId, new SkillInstallRequest("html-craft", null, false));
    }

    [TestMethod]
    public async Task Push_UpdatesPinnedInstallToCurrentVersionAndRepins()
    {
        var (options, sourceId, targets) = await SeedPublishedAsync("push-pinned", 1);
        var target = targets.Single();
        await InstallAsync(options, target);

        // Publish a second version from the source guide, leaving the install pinned to v1.
        await using (var db = new ApplicationDbContext(options))
        {
            var manifest = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == sourceId && f.RelativePath == "Skills/html-craft/SKILL.md");
            manifest.ContentBytes = Encoding.UTF8.GetBytes(
                SkillCatalogTestFixtures.SkillMarkdown.Replace(
                    "Build and verify single-file HTML pages.",
                    "Build, verify and screenshot HTML pages."));
            await db.SaveChangesAsync();
            var published = await new SkillCatalogService(db)
                .PublishFromAssistantAsync(sourceId, "html-craft");
            published.Version.Should().Be(2);
        }

        SkillPushToGuidesResultDto result;
        await using (var db = new ApplicationDbContext(options))
        {
            result = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
        }

        result.Name.Should().Be("html-craft");
        result.Version.Should().Be(2);
        result.Updated.Should().ContainSingle(r =>
            r.AssistantId == target && r.FromVersion == 1 && r.ToVersion == 2);
        result.Updated.Single().OverwroteLocalEdits.Should().BeFalse(
            "a pinned install at the previous version is not a local edit");
        result.Updated.Single().Error.Should().BeNull();

        await using var verify = new ApplicationDbContext(options);
        var meta = await verify.AssistantSkillMetas.SingleAsync(m => m.AssistantId == target);
        meta.CatalogVersion.Should().Be(2, "the push re-pins to the current snapshot");
        meta.SkillId.Should().NotBeNull();

        var manifestAfter = await verify.AssistantFiles.SingleAsync(f =>
            f.AssistantId == target && f.RelativePath == "Skills/html-craft/SKILL.md");
        Encoding.UTF8.GetString(manifestAfter.ContentBytes!).Should()
            .Contain("screenshot HTML pages");
    }

    [TestMethod]
    public async Task Push_OverwritesForkedInstallAndFlagsLocalEdits()
    {
        var (options, sourceId, targets) = await SeedPublishedAsync("push-forked", 1);
        var target = targets.Single();
        await InstallAsync(options, target);

        // Edit the installed SKILL.md and run the save-time meta sync: the fork rule drops the pin.
        await using (var db = new ApplicationDbContext(options))
        {
            var manifest = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == target && f.RelativePath == "Skills/html-craft/SKILL.md");
            manifest.ContentBytes = Encoding.UTF8.GetBytes(
                SkillCatalogTestFixtures.SkillMarkdown.Replace("# Body", "# My local notes"));
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(target);
        }

        await using (var db = new ApplicationDbContext(options))
        {
            var forked = await db.AssistantSkillMetas.SingleAsync(m => m.AssistantId == target);
            forked.SkillId.Should().BeNull("the local edit detached the pin");
        }

        SkillPushToGuidesResultDto result;
        await using (var db = new ApplicationDbContext(options))
        {
            result = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
        }

        result.Updated.Should().ContainSingle(r =>
            r.AssistantId == target
            && r.FromVersion == null
            && r.ToVersion == 1
            && r.OverwroteLocalEdits);

        await using var verify = new ApplicationDbContext(options);
        var manifestAfter = await verify.AssistantFiles.SingleAsync(f =>
            f.AssistantId == target && f.RelativePath == "Skills/html-craft/SKILL.md");
        Encoding.UTF8.GetString(manifestAfter.ContentBytes!)
            .Should().NotContain("My local notes", "the push replaces local edits with the snapshot");

        var meta = await verify.AssistantSkillMetas.SingleAsync(m => m.AssistantId == target);
        meta.SkillId.Should().NotBeNull("post-push bytes equal the snapshot, so the pin is truthful");
        meta.CatalogVersion.Should().Be(1);
    }

    [TestMethod]
    public async Task Push_LeavesGuidesWithoutTheSkillUntouched()
    {
        var (options, _, targets) = await SeedPublishedAsync("push-absent", 2);
        var holder = targets[0];
        var other = targets[1];
        await InstallAsync(options, holder);

        await using (var db = new ApplicationDbContext(options))
        {
            SkillCatalogTestFixtures.AddSkillFile(
                db, other, "Skills/other-skill/SKILL.md", SkillCatalogTestFixtures.SkillMarkdown);
            await db.SaveChangesAsync();
        }

        SkillPushToGuidesResultDto result;
        await using (var db = new ApplicationDbContext(options))
        {
            result = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
        }

        result.Updated.Should().ContainSingle(r => r.AssistantId == holder);
        result.Updated.Should().NotContain(r => r.AssistantId == other);
        result.SkippedGuidesWithoutSkill.Should().Be(1);

        await using var verify = new ApplicationDbContext(options);
        (await verify.AssistantFiles
            .Where(f => f.AssistantId == other && f.FolderKind == "Skill")
            .Select(f => f.RelativePath)
            .ToListAsync())
            .Should()
            .Equal(["Skills/other-skill/SKILL.md"], "the skill is not installed anywhere new");
    }

    [TestMethod]
    public async Task Push_UpdatesEveryGuideThatHoldsTheSkill()
    {
        var (options, _, targets) = await SeedPublishedAsync("push-two-holders", 2);
        await InstallAsync(options, targets[0]);
        await InstallAsync(options, targets[1]);

        SkillPushToGuidesResultDto result;
        await using (var db = new ApplicationDbContext(options))
        {
            result = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
        }

        result.Updated.Select(r => r.AssistantId).Should()
            .BeEquivalentTo(targets, "the set is the guides that have the skill");
        result.SkippedGuidesWithoutSkill.Should().Be(0);

        await using var verify = new ApplicationDbContext(options);
        (await verify.AssistantSkillMetas
            .Where(m => targets.Contains(m.AssistantId))
            .Select(m => m.CatalogVersion)
            .ToListAsync())
            .Should().AllBeEquivalentTo(1);
    }

    [TestMethod]
    public async Task Push_UnknownSkillName_FailsLikeTheExistingLookups()
    {
        var (options, _, _) = await SeedPublishedAsync("push-unknown", 1);
        await using var db = new ApplicationDbContext(options);
        await Assert.ThrowsExactlyAsync<SkillInstallService.SkillNotFoundException>(() =>
            new SkillInstallService(db).PushToGuidesAsync("not-in-the-catalog"));
    }

    [TestMethod]
    public async Task Push_EntryWithoutPublishedVersions_Fails()
    {
        var (options, sourceId, _) = await SeedPublishedAsync("push-noversions", 1);

        // A catalog entry whose snapshots are gone: the push has nothing to apply.
        await using (var db = new ApplicationDbContext(options))
        {
            var versions = await db.SkillVersions.Where(v => v.SkillId ==
                db.Skills.Single(s => s.Name == "html-craft").Id).ToListAsync();
            db.SkillVersions.RemoveRange(versions);
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(options))
        {
            (await db.Skills.AnyAsync(s => s.Name == "html-craft")).Should().BeTrue();
            await Assert.ThrowsExactlyAsync<SkillInstallService.SkillNoVersionsException>(() =>
                new SkillInstallService(db).PushToGuidesAsync("html-craft"));
        }

        _ = sourceId;
    }

    [TestMethod]
    public async Task Push_MatchesSkillFoldersCaseInsensitivelyLikeTheInstallPath()
    {
        // The install and materializer code case-normalizes skill folder keys; a guide whose files
        // sit under a differently cased folder must still be updated in place, not duplicated.
        var (options, _, targets) = await SeedPublishedAsync("push-case", 1);
        var target = targets.Single();
        await using (var db = new ApplicationDbContext(options))
        {
            SkillCatalogTestFixtures.AddSkillFile(
                db, target, "Skills/Html-Craft/SKILL.md", SkillCatalogTestFixtures.SkillMarkdown);
            SkillCatalogTestFixtures.AddSkillFile(
                db, target, "Skills/Html-Craft/scripts/build.sh", "echo local build");
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(target);
        }

        SkillPushToGuidesResultDto result;
        await using (var db = new ApplicationDbContext(options))
        {
            result = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
        }

        result.Updated.Should().ContainSingle(r => r.AssistantId == target);

        await using var verify = new ApplicationDbContext(options);
        var paths = await verify.AssistantFiles
            .Where(f => f.AssistantId == target && f.FolderKind == "Skill")
            .Select(f => f.RelativePath)
            .ToListAsync();
        paths.Should().NotContain(p => p.StartsWith("Skills/Html-Craft", StringComparison.Ordinal),
            "the snapshot replaces the case-variant package instead of adding a second one");
        paths.OrderBy(p => p, StringComparer.Ordinal).Should().Equal(
            "Skills/html-craft/SKILL.md",
            "Skills/html-craft/references/setup.md",
            "Skills/html-craft/scripts/build.sh");
        (await verify.AssistantSkillMetas.CountAsync(m => m.AssistantId == target))
            .Should().Be(1, "one canonical meta row, no case-variant duplicate");
    }
}
