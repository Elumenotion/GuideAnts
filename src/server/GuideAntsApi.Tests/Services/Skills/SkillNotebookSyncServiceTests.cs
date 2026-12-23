using System.Text;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Guides.Skills;
using GuideAntsApi.Services.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Skills;

/// <summary>
/// Re-materialization of a skill's scripts/assets payload into the notebooks that already use it
/// (R5 global, R6 guide-side). Filesystem assertions run against a temp directory per notebook
/// root, the same shape the creation-path tests use.
/// </summary>
[TestClass]
public sealed class SkillNotebookSyncServiceTests : IDisposable
{
    private readonly string _storageRoot =
        Path.Combine(Path.GetTempPath(), "guideants_skill_push_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }

    private static DbContextOptions<ApplicationDbContext> NewOptions(string tag) =>
        new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"skill-notebook-push-{tag}-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

    private sealed record Harness(
        DbContextOptions<ApplicationDbContext> Options,
        Guid ProjectId,
        Guid GuideId,
        Guid NotebookId,
        string NotebookRoot);

    /// <summary>One project, one guide holding scripts/a.py plus SKILL.md, one notebook bound to it
    /// with the creation-time materialization already on disk.</summary>
    private async Task<Harness> SeedAsync(
        string tag,
        string scriptContent = "print('v1')",
        bool materializeAtCreation = true)
    {
        var options = NewOptions(tag);
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();

        await using (var db = new ApplicationDbContext(options))
        {
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "Push Project"  });
            db.Assistants.Add(new Assistant
            {
                Id = guideId,
                Name = "Push Guide",
                Kind = AssistantKind.Guide,
                IsActive = true,
                Created = DateTime.UtcNow,
            });
            AddSkillFile(db, guideId, "Skills/html-craft/SKILL.md",
                SkillCatalogTestFixtures.SkillMarkdown);
            AddSkillFile(db, guideId, "Skills/html-craft/scripts/a.py", scriptContent);
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(guideId);

            db.Notebooks.Add(new Notebook
            {
                Id = notebookId,
                ProjectId = projectId,
                Title = "Notebook of the guide",
                GuideId = guideId,
                Created = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var root = NotebookRoot(projectId, notebookId);
        if (materializeAtCreation)
        {
            WriteNotebookFile(root, "Resources/Skills/html-craft/scripts/a.py", scriptContent);
            WriteNotebookFile(root, "Output/Skills/html-craft/scripts/a.py", scriptContent);
            await using var db = new ApplicationDbContext(options);
            var row = new NotebookFile
            {
                NotebookId = notebookId,
                RelativePath = "Resources/Skills/html-craft/scripts/a.py",
                FileSize = Encoding.UTF8.GetByteCount(scriptContent),
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = new string('0', 64),
                Created = DateTime.UtcNow,
            };
            row.GenerateDocumentId(notebookId);
            db.NotebookFiles.Add(row);
            await db.SaveChangesAsync();
        }

        return new Harness(options, projectId, guideId, notebookId, root);
    }

    private string NotebookRoot(Guid projectId, Guid notebookId) =>
        Path.Combine(_storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());

    /// <summary>A minimal valid manifest whose frontmatter name matches its skill folder.</summary>
    private static string SkillMd(string name, string description = "Test skill.") =>
        $"---\nname: {name}\ndescription: {description}\n---\n# Body";

    private static void AddSkillFile(
        ApplicationDbContext db, Guid assistantId, string relativePath, string content) =>
        db.AssistantFiles.Add(new AssistantFile
        {
            AssistantId = assistantId,
            FolderKind = "Skill",
            RelativePath = relativePath,
            ContentBytes = Encoding.UTF8.GetBytes(content),
            ContentType = "text/markdown",
            Created = DateTime.UtcNow,
        });

    private static void WriteNotebookFile(string notebookRoot, string relativePath, string content)
    {
        var full = Path.Combine(notebookRoot,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private SkillNotebookSyncService ResolverFor(Harness h, ApplicationDbContext db) =>
        new(db, new PerNotebookResolver(_storageRoot), NullLogger<SkillNotebookSyncService>.Instance);

    /// <summary>Maps (projectId, notebookId) onto the temp layout the assertions read.</summary>
    private sealed class PerNotebookResolver(string storageRoot) : IStoragePathResolver
    {
        public string GetStorageRoot() => storageRoot;
        public string GetProjectRootPath(Guid projectId) => Path.Combine(storageRoot, projectId.ToString());
        public string GetNotebookRootPath(Guid projectId, Guid notebookId) =>
            Path.Combine(storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());
        public string GetContainerNotebookRootPath(Guid projectId, Guid notebookId) =>
            GetNotebookRootPath(projectId, notebookId);
        public string GetContentAddressablePath(Guid projectId, string contentHash) =>
            Path.Combine(storageRoot, "cas", contentHash);
        public string GetProjectMarkdownShadowPath(Guid projectId, string contentHash) =>
            Path.Combine(storageRoot, "shadow", contentHash);
        public string GetNotebookMarkdownShadowPath(Guid projectId, Guid notebookId, string contentHash) =>
            Path.Combine(GetNotebookRootPath(projectId, notebookId), "markdown", contentHash);
        public void InvalidateProject(Guid projectId) { }
        public void InvalidateNotebook(Guid notebookId) { }

        public string GetProjectSharedRoot(Guid projectId) =>
            Path.Combine(GetStorageRoot(), "projects", "shared", projectId.ToString());

        public string GetSharedFolderRoot(Guid projectId, string folderKey) =>
            Path.Combine(GetProjectSharedRoot(projectId), folderKey);

        public bool IsPathUnderStorageRoot(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            var root = Path.GetFullPath(GetStorageRoot())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(candidate)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return string.Equals(full, root, StringComparison.Ordinal)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Push_WritesGuideBytesCreatesOutputProjectionAndRow()
    {
        var h = await SeedAsync("write", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ResolverFor(h, db).PushSkillToNotebooksAsync("html-craft");
            result.Notebooks.Should().ContainSingle(n =>
                n.NotebookId == h.NotebookId && n.FilesWritten == 1 && n.FilesRemoved == 0);
        }

        var resource = Path.Combine(h.NotebookRoot, "Resources", "Skills", "html-craft",
            "scripts", "a.py");
        File.Exists(resource).Should().BeTrue();
        (await File.ReadAllTextAsync(resource)).Should().Be("print('v1')");

        var output = Path.Combine(h.NotebookRoot, "Output", "Skills", "html-craft",
            "scripts", "a.py");
        if (OperatingSystem.IsLinux())
        {
            File.Exists(output).Should().BeTrue();
            (File.GetAttributes(output) & FileAttributes.ReparsePoint).Should().NotBe(0);
            (await File.ReadAllTextAsync(output)).Should().Be("print('v1')",
                "the projection resolves to the resource file just written");
        }

        await using var verify = new ApplicationDbContext(h.Options);
        var row = await verify.NotebookFiles.SingleAsync(f => f.NotebookId == h.NotebookId);
        row.RelativePath.Should().Be("Resources/Skills/html-craft/scripts/a.py");
        row.FileHash.Should().NotBeEmpty();
        row.FileHash.Length.Should().Be(64);
        row.FileSize.Should().Be(Encoding.UTF8.GetByteCount("print('v1')"));
        row.DocumentId.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task Push_ChangedGuideFile_ReplacesContentAndUpdatesRowWithoutAddingOne()
    {
        var h = await SeedAsync("update");

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var file = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == h.GuideId && f.RelativePath == "Skills/html-craft/scripts/a.py");
            file.ContentBytes = Encoding.UTF8.GetBytes("print('v2 changed')");
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ResolverFor(h, db).PushSkillToNotebooksAsync("html-craft");
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 1 && n.FilesRemoved == 0);
        }

        var resource = Path.Combine(h.NotebookRoot, "Resources", "Skills", "html-craft",
            "scripts", "a.py");
        (await File.ReadAllTextAsync(resource)).Should().Be("print('v2 changed')");

        await using var verify = new ApplicationDbContext(h.Options);
        (await verify.NotebookFiles.CountAsync(f => f.NotebookId == h.NotebookId))
            .Should().Be(1, "the existing row is updated, not duplicated");
        var row = await verify.NotebookFiles.SingleAsync(f => f.NotebookId == h.NotebookId);
        row.FileSize.Should().Be(Encoding.UTF8.GetByteCount("print('v2 changed')"));
        row.FileHash.Should().NotBe(new string('0', 64));
    }

    [TestMethod]
    public async Task Push_RemovesFileThatTheGuideNoLongerHas()
    {
        var h = await SeedAsync("remove");
        // A script the notebook materialized at creation time that the guide has since deleted.
        WriteNotebookFile(h.NotebookRoot,
            "Resources/Skills/html-craft/scripts/gone.py", "print('gone')");
        WriteNotebookFile(h.NotebookRoot,
            "Output/Skills/html-craft/scripts/gone.py", "print('gone')");
        await using (var db = new ApplicationDbContext(h.Options))
        {
            var row = new NotebookFile
            {
                NotebookId = h.NotebookId,
                RelativePath = "Resources/Skills/html-craft/scripts/gone.py",
                FileSize = 13,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = new string('1', 64),
                Created = DateTime.UtcNow,
            };
            row.GenerateDocumentId(h.NotebookId);
            db.NotebookFiles.Add(row);
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ResolverFor(h, db).PushSkillToNotebooksAsync("html-craft");
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 1 && n.FilesRemoved == 1);
        }

        File.Exists(Path.Combine(h.NotebookRoot, "Resources", "Skills", "html-craft",
            "scripts", "gone.py")).Should().BeFalse();
        if (OperatingSystem.IsLinux())
        {
            File.Exists(Path.Combine(h.NotebookRoot, "Output", "Skills", "html-craft",
                "scripts", "gone.py")).Should().BeFalse("its projection goes too");
        }
        await using var verify = new ApplicationDbContext(h.Options);
        (await verify.NotebookFiles.AnyAsync(f =>
            f.RelativePath == "Resources/Skills/html-craft/scripts/gone.py")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Push_LeavesOtherGuidesNotebooksAndUnboundNotebooksUntouched()
    {
        var h = await SeedAsync("scope");
        var otherProject = Guid.NewGuid();
        var otherGuide = Guid.NewGuid();
        var otherNotebook = Guid.NewGuid();
        var unboundNotebook = Guid.NewGuid();

        await using (var db = new ApplicationDbContext(h.Options))
        {
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = otherProject, Title = "Other"  });
            db.Assistants.Add(new Assistant
            {
                Id = otherGuide, Name = "Other Guide", Kind = AssistantKind.Guide,
                IsActive = true, Created = DateTime.UtcNow,
            });
            AddSkillFile(db, otherGuide, "Skills/other/SKILL.md", SkillMd("other"));
            AddSkillFile(db, otherGuide, "Skills/other/scripts/keep.py", "print('keep')");
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(otherGuide);

            db.Notebooks.Add(new Notebook
            {
                Id = otherNotebook, ProjectId = otherProject, Title = "Other notebook",
                GuideId = otherGuide, Created = DateTime.UtcNow,
            });
            db.Notebooks.Add(new Notebook
            {
                Id = unboundNotebook, ProjectId = otherProject, Title = "Unbound",
                GuideId = null, Created = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var otherRoot = NotebookRoot(otherProject, otherNotebook);
        var unboundRoot = NotebookRoot(otherProject, unboundNotebook);
        WriteNotebookFile(otherRoot, "Resources/Skills/other/scripts/keep.py", "print('keep')");
        WriteNotebookFile(unboundRoot, "Resources/Skills/html-craft/scripts/a.py", "print('mine')");
        await using (var db = new ApplicationDbContext(h.Options))
        {
            foreach (var (nb, path) in new[]
                     {
                         (otherNotebook, "Resources/Skills/other/scripts/keep.py"),
                         (unboundNotebook, "Resources/Skills/html-craft/scripts/a.py"),
                     })
            {
                var row = new NotebookFile
                {
                    NotebookId = nb,
                    RelativePath = path,
                    FileSize = 12,
                    LastModifiedUtc = DateTime.UtcNow,
                    FileHash = new string('7', 64),
                    Created = DateTime.UtcNow,
                };
                row.GenerateDocumentId(nb);
                db.NotebookFiles.Add(row);
            }

            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ResolverFor(h, db).PushSkillToNotebooksAsync("html-craft");
            result.Notebooks.Select(n => n.NotebookId).Should()
                .Equal([h.NotebookId],
                    "only notebooks of guides that have a payload for this skill are written to");
            result.Notebooks.Should().NotContain(n =>
                n.NotebookId == otherNotebook || n.NotebookId == unboundNotebook);
        }

        (await File.ReadAllTextAsync(Path.Combine(otherRoot, "Resources", "Skills", "other",
            "scripts", "keep.py"))).Should().Be("print('keep')");
        (await File.ReadAllTextAsync(Path.Combine(unboundRoot, "Resources", "Skills", "html-craft",
            "scripts", "a.py"))).Should().Be("print('mine')");
        Directory.Exists(Path.Combine(unboundRoot, "Resources", "Skills", "html-craft", "scripts"))
            .Should().BeTrue();
        await using var verify = new ApplicationDbContext(h.Options);
        (await verify.NotebookFiles.CountAsync(f => f.NotebookId == otherNotebook))
            .Should().Be(1);
        (await verify.NotebookFiles.CountAsync(f => f.NotebookId == unboundNotebook))
            .Should().Be(1);
    }

    [TestMethod]
    public async Task PushForGuide_TouchesOnlyThatGuidesNotebooks()
    {
        var h = await SeedAsync("guide-scope");

        // A second guide that also has the skill, with its own notebook, plus a notebook of the
        // first guide's project bound to a guide without the skill.
        var otherGuide = Guid.NewGuid();
        var otherNotebook = Guid.NewGuid();
        await using (var db = new ApplicationDbContext(h.Options))
        {
            db.Assistants.Add(new Assistant
            {
                Id = otherGuide, Name = "Second Guide", Kind = AssistantKind.Guide,
                IsActive = true, Created = DateTime.UtcNow,
            });
            AddSkillFile(db, otherGuide, "Skills/html-craft/SKILL.md",
                SkillCatalogTestFixtures.SkillMarkdown);
            AddSkillFile(db, otherGuide, "Skills/html-craft/scripts/a.py", "print('second')");
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(otherGuide);

            db.Notebooks.Add(new Notebook
            {
                Id = otherNotebook, ProjectId = h.ProjectId, Title = "Second notebook",
                GuideId = otherGuide, Created = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        WriteNotebookFile(NotebookRoot(h.ProjectId, otherNotebook),
            "Resources/Skills/html-craft/scripts/a.py", "print('second')");

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ResolverFor(h, db)
                .PushSkillToNotebooksForGuideAsync(h.GuideId, "html-craft");
            result.Notebooks.Select(n => n.NotebookId).Should().Equal([h.NotebookId]);
        }

        (await File.ReadAllTextAsync(Path.Combine(
            NotebookRoot(h.ProjectId, otherNotebook), "Resources", "Skills", "html-craft",
            "scripts", "a.py"))).Should().Be("print('second')");

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var all = await ResolverFor(h, db).PushSkillToNotebooksAsync("html-craft");
            all.Notebooks.Select(n => n.NotebookId).Should()
                .Contain(x => x == otherNotebook, "the global variant does cover it");
        }
    }

    [TestMethod]
    public async Task Push_SkillWithOnlyManifest_ReportsZeroWrittenWithoutError()
    {
        var h = await SeedAsync("manifest-only", materializeAtCreation: false);
        await using (var db = new ApplicationDbContext(h.Options))
        {
            var scripts = await db.AssistantFiles.Where(f =>
                f.AssistantId == h.GuideId && f.RelativePath.EndsWith("scripts/a.py"))
                .ToListAsync();
            db.AssistantFiles.RemoveRange(scripts);
            await db.SaveChangesAsync();
        }

        await using var db2 = new ApplicationDbContext(h.Options);
        var result = await ResolverFor(h, db2).PushSkillToNotebooksAsync("html-craft");
        result.Notebooks.Should().ContainSingle(n =>
            n.NotebookId == h.NotebookId && n.FilesWritten == 0 && n.FilesRemoved == 0);
    }

    [TestMethod]
    public async Task Push_GuideWithoutNotebooks_ReturnsEmptyList()
    {
        var options = NewOptions("no-notebooks");
        var guideId = Guid.NewGuid();
        await using (var db = new ApplicationDbContext(options))
        {
            db.Assistants.Add(new Assistant
            {
                Id = guideId, Name = "Alone", Kind = AssistantKind.Guide,
                IsActive = true, Created = DateTime.UtcNow,
            });
            AddSkillFile(db, guideId, "Skills/html-craft/SKILL.md",
                SkillCatalogTestFixtures.SkillMarkdown);
            await db.SaveChangesAsync();
        }

        await using var db2 = new ApplicationDbContext(options);
        var service = new SkillNotebookSyncService(
            db2, new PerNotebookResolver(_storageRoot),
            NullLogger<SkillNotebookSyncService>.Instance);
        var result = await service.PushSkillToNotebooksForGuideAsync(guideId, "html-craft");
        result.Notebooks.Should().BeEmpty("0 targets is an explicit empty result, not a silent success");
    }

    /// <summary>The service is name-scoped, not catalog-scoped: a name no guide holds resolves to
    /// an empty target set (the store endpoint turns an unknown catalog entry into 404).</summary>
    [TestMethod]
    public async Task Push_NameNoGuideHolds_ReturnsEmptyTargetSet()
    {
        var h = await SeedAsync("unknown");
        await using var db = new ApplicationDbContext(h.Options);
        var result = await ResolverFor(h, db).PushSkillToNotebooksAsync("never-published");
        result.Name.Should().Be("never-published");
        result.Notebooks.Should().BeEmpty();
    }

    /// <summary>Test 13: the combined action's scope (R7a). Guides A (pinned) and B (forked) are
    /// updated, C is not; notebooks n1 (of A) is updated, n2 (of C) and n3 (unbound) are untouched
    /// byte-for-byte, and the results list exactly A, B and n1.</summary>
    [TestMethod]
    public async Task CombinedPush_IsExistenceScoped()
    {
        var options = NewOptions("combined");
        var projectId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var guideA = Guid.NewGuid();
        var guideB = Guid.NewGuid();
        var guideC = Guid.NewGuid();
        var n1 = Guid.NewGuid();
        var n2 = Guid.NewGuid();
        var n3 = Guid.NewGuid();

        await using (var db = new ApplicationDbContext(options))
        {
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "Combined"  });
            foreach (var (id, name, kind) in new[]
                     {
                         (sourceId, "Source", AssistantKind.Guide),
                         (guideA, "A", AssistantKind.Guide),
                         (guideB, "B", AssistantKind.Guide),
                         (guideC, "C", AssistantKind.Guide),
                     })
            {
                db.Assistants.Add(new Assistant
                {
                    Id = id, Name = name, Kind = kind, IsActive = true, Created = DateTime.UtcNow,
                });
            }

            AddSkillFile(db, sourceId, "Skills/html-craft/SKILL.md",
                SkillCatalogTestFixtures.SkillMarkdown);
            AddSkillFile(db, sourceId, "Skills/html-craft/scripts/a.py", "print('v1')");
            await db.SaveChangesAsync();

            await new SkillCatalogService(db).PublishFromAssistantAsync(sourceId, "html-craft");

            // A installs from the store (pinned); B gets a forked local copy; C has a different skill.
            await new SkillInstallService(db)
                .InstallAsync(guideA, new SkillInstallRequest("html-craft", null, false));
            AddSkillFile(db, guideB, "Skills/html-craft/SKILL.md",
                SkillCatalogTestFixtures.SkillMarkdown);
            AddSkillFile(db, guideB, "Skills/html-craft/scripts/a.py", "print('B local')");
            AddSkillFile(db, guideC, "Skills/unrelated/SKILL.md", SkillMd("unrelated"));
            AddSkillFile(db, guideC, "Skills/unrelated/scripts/c.py", "print('c')");
            await db.SaveChangesAsync();
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(guideB);
            await new AssistantSkillMetaSync(db).SyncAssistantAsync(guideC);

            db.Notebooks.Add(new Notebook
            {
                Id = n1, ProjectId = projectId, Title = "n1 of A", GuideId = guideA,
                Created = DateTime.UtcNow,
            });
            db.Notebooks.Add(new Notebook
            {
                Id = n2, ProjectId = projectId, Title = "n2 of C", GuideId = guideC,
                Created = DateTime.UtcNow,
            });
            db.Notebooks.Add(new Notebook
            {
                Id = n3, ProjectId = projectId, Title = "n3 unbound", GuideId = null,
                Created = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // On-disk state at creation time.
        var n1Root = NotebookRoot(projectId, n1);
        var n2Root = NotebookRoot(projectId, n2);
        var n3Root = NotebookRoot(projectId, n3);
        WriteNotebookFile(n1Root, "Resources/Skills/html-craft/scripts/a.py", "print('v1')");
        WriteNotebookFile(n2Root, "Resources/Skills/unrelated/scripts/c.py", "print('c')");
        WriteNotebookFile(n3Root, "Resources/notes.txt", "keep me");
        var n2Mtime = File.GetLastWriteTimeUtc(
            Path.Combine(n2Root, "Resources", "Skills", "unrelated", "scripts", "c.py"));
        var n3Mtime = File.GetLastWriteTimeUtc(Path.Combine(n3Root, "Resources", "notes.txt"));

        await using (var db = new ApplicationDbContext(options))
        {
            // The catalog moves ahead; the push is what carries it out.
            var manifest = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == sourceId && f.RelativePath == "Skills/html-craft/SKILL.md");
            manifest.ContentBytes = Encoding.UTF8.GetBytes(
                SkillCatalogTestFixtures.SkillMarkdown.Replace("# Body", "# v2"));
            var script = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == sourceId && f.RelativePath == "Skills/html-craft/scripts/a.py");
            script.ContentBytes = Encoding.UTF8.GetBytes("print('v2')");
            await db.SaveChangesAsync();
            await new SkillCatalogService(db).PublishFromAssistantAsync(sourceId, "html-craft");
        }

        SkillPushToGuidesResultDto guides;
        SkillPushToNotebooksResultDto notebooks;
        await using (var db = new ApplicationDbContext(options))
        {
            // Exactly the order the combined endpoint uses: guides first, then notebooks.
            guides = await new SkillInstallService(db).PushToGuidesAsync("html-craft");
            notebooks = await new SkillNotebookSyncService(
                db, new PerNotebookResolver(_storageRoot),
                NullLogger<SkillNotebookSyncService>.Instance)
                .PushSkillToNotebooksAsync("html-craft");
        }

        guides.Updated.Select(u => u.AssistantId).Should().BeEquivalentTo([guideA, guideB]);
        guides.Updated.Should().Contain(u => u.AssistantId == guideB && u.OverwroteLocalEdits);
        guides.Updated.Should().NotContain(u => u.AssistantId == guideC);

        notebooks.Notebooks.Select(n => n.NotebookId).Should().Equal([n1]);

        (await File.ReadAllTextAsync(Path.Combine(n1Root, "Resources", "Skills", "html-craft",
            "scripts", "a.py"))).Should().Be("print('v2')");

        // Untouched, byte-for-byte.
        (await File.ReadAllTextAsync(Path.Combine(n2Root, "Resources", "Skills", "unrelated",
            "scripts", "c.py"))).Should().Be("print('c')");
        File.GetLastWriteTimeUtc(Path.Combine(n2Root, "Resources", "Skills", "unrelated",
            "scripts", "c.py")).Should().Be(n2Mtime);
        (await File.ReadAllTextAsync(Path.Combine(n3Root, "Resources", "notes.txt")))
            .Should().Be("keep me");
        File.GetLastWriteTimeUtc(Path.Combine(n3Root, "Resources", "notes.txt"))
            .Should().Be(n3Mtime);

        await using var verify = new ApplicationDbContext(options);
        var cPaths = await verify.AssistantFiles
            .Where(f => f.AssistantId == guideC).Select(f => f.RelativePath).ToListAsync();
        cPaths.Should().NotContain(p => p.Contains("html-craft"),
            "C never receives an install it did not have");
        (await verify.NotebookFiles.CountAsync(f => f.NotebookId == n2)).Should().Be(0);
        (await verify.NotebookFiles.CountAsync(f => f.NotebookId == n3)).Should().Be(0);
    }
}
