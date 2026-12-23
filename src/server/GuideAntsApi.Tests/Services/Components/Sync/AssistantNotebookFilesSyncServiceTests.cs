using System.Text;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Components.Sync;

/// <summary>
/// Post-save re-materialization of a guide's own Notebook Files (FolderKind "CodeInterpreter")
/// into the notebooks bound to it: exact match, guide-scoped only. Filesystem assertions run
/// against a temp directory per notebook root, the same shape the skill push tests use.
/// </summary>
[TestClass]
public sealed class AssistantNotebookFilesSyncServiceTests : IDisposable
{
    private readonly string _storageRoot =
        Path.Combine(Path.GetTempPath(), "guideants_notebook_files_sync_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }

    private static DbContextOptions<ApplicationDbContext> NewOptions(string tag) =>
        new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"notebook-files-sync-{tag}-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

    private sealed record Harness(
        DbContextOptions<ApplicationDbContext> Options,
        Guid ProjectId,
        Guid GuideId,
        Guid NotebookId,
        string NotebookRoot,
        Guid? HostGuideId = null);

    /// <summary>One project, one guide with two CodeInterpreter files, one bound notebook whose
    /// creation-time materialization is on disk when requested.</summary>
    private async Task<Harness> SeedAsync(
        string tag,
        string aContent = "a-v1",
        string bContent = "b-v1",
        bool materializeAtCreation = true,
        bool includeStale = false)
    {
        var options = NewOptions(tag);
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();

        await using (var db = new ApplicationDbContext(options))
        {
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "Sync Project"  });
            db.Assistants.Add(new Assistant
            {
                Id = guideId,
                Name = "Sync Guide",
                Kind = AssistantKind.Guide,
                IsActive = true,
                Created = DateTime.UtcNow,
            });
            AddCodeInterpreterFile(db, guideId, "a.py", aContent);
            AddCodeInterpreterFile(db, guideId, "data/b.csv", bContent);
            await db.SaveChangesAsync();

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
            WriteNotebookFile(root, "Resources/a.py", aContent);
            WriteNotebookFile(root, "Output/a.py", aContent);
            WriteNotebookFile(root, "Resources/b.csv", bContent);
            WriteNotebookFile(root, "Output/b.csv", bContent);

            // A crew payload that the guide-side sync must never touch.
            WriteNotebookFile(root, "Resources/crew-Mia/crew.py", "crew-v1");
            WriteNotebookFile(root, "Output/crew.py", "crew-v1");
            if (includeStale)
            {
                // A top-level guide-namespace file the guide no longer holds.
                WriteNotebookFile(root, "Resources/gone.py", "gone");
                WriteNotebookFile(root, "Output/gone.py", "gone");
            }

            await using var db = new ApplicationDbContext(options);
            foreach (var (rel, content) in new[]
            {
                ("Resources/a.py", aContent),
                ("Resources/b.csv", bContent),
            })
            {
                var row = new NotebookFile
                {
                    NotebookId = notebookId,
                    RelativePath = rel,
                    FileSize = Encoding.UTF8.GetByteCount(content),
                    LastModifiedUtc = DateTime.UtcNow,
                    FileHash = new string('0', 64),
                    Created = DateTime.UtcNow,
                };
                row.GenerateDocumentId(notebookId);
                db.NotebookFiles.Add(row);
            }
            if (includeStale)
            {
                var row = new NotebookFile
                {
                    NotebookId = notebookId,
                    RelativePath = "Resources/gone.py",
                    FileSize = 4,
                    LastModifiedUtc = DateTime.UtcNow,
                    FileHash = new string('0', 64),
                    Created = DateTime.UtcNow,
                };
                row.GenerateDocumentId(notebookId);
                db.NotebookFiles.Add(row);
            }
            await db.SaveChangesAsync();
        }

        return new Harness(options, projectId, guideId, notebookId, root);
    }

    private string NotebookRoot(Guid projectId, Guid notebookId) =>
        Path.Combine(_storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());

    private static void AddCodeInterpreterFile(
        ApplicationDbContext db, Guid assistantId, string relativePath, string content) =>
        db.AssistantFiles.Add(new AssistantFile
        {
            AssistantId = assistantId,
            FolderKind = "CodeInterpreter",
            RelativePath = relativePath,
            ContentBytes = Encoding.UTF8.GetBytes(content),
            ContentType = "text/plain",
            Created = DateTime.UtcNow,
        });

    private static void WriteNotebookFile(string notebookRoot, string relativePath, string content)
    {
        var full = Path.Combine(notebookRoot,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private AssistantNotebookFilesSyncService ServiceFor(Harness h, ApplicationDbContext db) =>
        new(db, new PerNotebookResolver(_storageRoot), NullLogger<AssistantNotebookFilesSyncService>.Instance);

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
    public async Task Sync_WritesGuideBytesCreatesOutputProjectionAndRows()
    {
        var h = await SeedAsync("write", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Name.Should().Be("Guide Notebook Files");
            result.Notebooks.Should().ContainSingle(n =>
                n.NotebookId == h.NotebookId && n.FilesWritten == 2 && n.FilesRemoved == 0);
        }

        var a = Path.Combine(h.NotebookRoot, "Resources", "a.py");
        File.Exists(a).Should().BeTrue();
        (await File.ReadAllTextAsync(a)).Should().Be("a-v1");

        // A subpath in the guide's RelativePath flattens to the file name.
        var b = Path.Combine(h.NotebookRoot, "Resources", "b.csv");
        File.Exists(b).Should().BeTrue();
        (await File.ReadAllTextAsync(b)).Should().Be("b-v1");

        var output = Path.Combine(h.NotebookRoot, "Output", "a.py");
        if (OperatingSystem.IsLinux())
        {
            File.Exists(output).Should().BeTrue();
            (File.GetAttributes(output) & FileAttributes.ReparsePoint).Should().NotBe(0);
            (await File.ReadAllTextAsync(output)).Should().Be("a-v1",
                "the projection resolves to the resource file just written");
        }

        await using var verify = new ApplicationDbContext(h.Options);
        var rows = await verify.NotebookFiles
            .Where(f => f.NotebookId == h.NotebookId)
            .ToListAsync();
        rows.Select(f => f.RelativePath).Should()
            .BeEquivalentTo(new[] { "Resources/a.py", "Resources/b.csv" });
        var rowA = rows.Single(f => f.RelativePath == "Resources/a.py");
        rowA.FileHash.Length.Should().Be(64);
        rowA.FileSize.Should().Be(Encoding.UTF8.GetByteCount("a-v1"));
        rowA.DocumentId.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task Sync_ChangedGuideFile_ReplacesContentAndUpdatesRowWithoutAddingOne()
    {
        var h = await SeedAsync("update");

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var file = await db.AssistantFiles.SingleAsync(f =>
                f.AssistantId == h.GuideId && f.RelativePath == "a.py");
            file.ContentBytes = Encoding.UTF8.GetBytes("a-v2 changed");
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 2 && n.FilesRemoved == 0);
        }

        var a = Path.Combine(h.NotebookRoot, "Resources", "a.py");
        (await File.ReadAllTextAsync(a)).Should().Be("a-v2 changed");

        await using var verify = new ApplicationDbContext(h.Options);
        var row = await verify.NotebookFiles.SingleAsync(f =>
            f.NotebookId == h.NotebookId && f.RelativePath == "Resources/a.py");
        row.FileSize.Should().Be(Encoding.UTF8.GetByteCount("a-v2 changed"));
        row.FileHash.Should().NotBe(new string('0', 64));
    }

    [TestMethod]
    public async Task Sync_RemovesTopLevelFileThatTheGuideNoLongerHas()
    {
        var h = await SeedAsync("remove", includeStale: true);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 2 && n.FilesRemoved == 1);
        }

        var gone = Path.Combine(h.NotebookRoot, "Resources", "gone.py");
        File.Exists(gone).Should().BeFalse();
        var goneOutput = Path.Combine(h.NotebookRoot, "Output", "gone.py");
        File.Exists(goneOutput).Should().BeFalse();

        await using var verify = new ApplicationDbContext(h.Options);
        (await verify.NotebookFiles.AnyAsync(f =>
            f.NotebookId == h.NotebookId && f.RelativePath == "Resources/gone.py")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Sync_NeverTouchesCrewPayloadsOrSubdirectories()
    {
        var h = await SeedAsync("crew");
        WriteNotebookFile(h.NotebookRoot, "Resources/crew-Mia/extra.py", "crew-stale");
        WriteNotebookFile(h.NotebookRoot, "Output/extra.py", "crew-stale");
        await using (var db = new ApplicationDbContext(h.Options))
        {
            var row = new NotebookFile
            {
                NotebookId = h.NotebookId,
                RelativePath = "Resources/crew-Mia/extra.py",
                FileSize = 10,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = new string('0', 64),
                Created = DateTime.UtcNow,
            };
            row.GenerateDocumentId(h.NotebookId);
            db.NotebookFiles.Add(row);
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.FilesRemoved == 0,
                "crew payloads live below a subdirectory and are out of the guide's namespace");
        }

        var crew = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "crew.py");
        File.Exists(crew).Should().BeTrue();
        var crewExtra = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "extra.py");
        File.Exists(crewExtra).Should().BeTrue();
    }

    [TestMethod]
    public async Task Sync_NoGuideFiles_IsANoOpAndSkipsTheStaleSweep()
    {
        var h = await SeedAsync("noop", includeStale: true);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var rows = await db.AssistantFiles
                .Where(f => f.AssistantId == h.GuideId)
                .ToListAsync();
            db.AssistantFiles.RemoveRange(rows);
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 0 && n.FilesRemoved == 0);
        }

        // The stale top-level file survives: an unconfigured guide must not mass-delete.
        var gone = Path.Combine(h.NotebookRoot, "Resources", "gone.py");
        File.Exists(gone).Should().BeTrue();
        var a = Path.Combine(h.NotebookRoot, "Resources", "a.py");
        File.Exists(a).Should().BeTrue();
    }

    [TestMethod]
    public async Task Sync_NoNotebooksBound_ReturnsEmptyListNotFailure()
    {
        var h = await SeedAsync("empty", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var rows = await db.Notebooks.ToListAsync();
            db.Notebooks.RemoveRange(rows);
            await db.SaveChangesAsync();
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().BeEmpty();
        }
    }

    [TestMethod]
    public async Task Sync_UnknownGuide_ThrowsNotFound()
    {
        var h = await SeedAsync("missing", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var act = async () => await ServiceFor(h, db).SyncNotebookFilesAsync(
                Guid.NewGuid());
            await act.Should().ThrowAsync<InvalidOperationException>();
        }
    }

    [TestMethod]
    public async Task Sync_SecondNotebookOfSameGuide_ReceivesTheFiles()
    {
        var h = await SeedAsync("multi", materializeAtCreation: false);

        var secondNotebookId = Guid.NewGuid();
        await using (var db = new ApplicationDbContext(h.Options))
        {
            db.Notebooks.Add(new Notebook
            {
                Id = secondNotebookId,
                ProjectId = h.ProjectId,
                Title = "Second notebook",
                GuideId = h.GuideId,
                Created = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().HaveCount(2);
            result.Notebooks.Should().OnlyContain(n => n.FilesWritten == 2 && n.FilesRemoved == 0);
        }

        var secondRoot = NotebookRoot(h.ProjectId, secondNotebookId);
        var a = Path.Combine(secondRoot, "Resources", "a.py");
        File.Exists(a).Should().BeTrue();
        (await File.ReadAllTextAsync(a)).Should().Be("a-v1");
    }

    /// <summary>Assistant side: one crew member with two CodeInterpreter files, one guide that
    /// has it in crew (and one that does not), notebook(s) bound to the crewed guide.</summary>
    private async Task<Harness> SeedCrewAsync(
        string tag,
        string crewName = "Mia",
        string fileContent = "crew-v1",
        bool materializeAtCreation = true,
        bool includeStale = false,
        bool addUncrewedGuide = false)
    {
        var options = NewOptions(tag);
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();

        await using (var db = new ApplicationDbContext(options))
        {
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "Sync Project"  });
            db.Assistants.Add(new Assistant
            {
                Id = guideId,
                Name = "Crew Host Guide",
                Kind = AssistantKind.Guide,
                IsActive = true,
                Created = DateTime.UtcNow,
            });
            db.Assistants.Add(new Assistant
            {
                Id = memberId,
                Name = crewName,
                Kind = AssistantKind.Assistant,
                IsActive = true,
                Created = DateTime.UtcNow,
            });
            AddCodeInterpreterFile(db, memberId, "notes.md", fileContent);
            AddCodeInterpreterFile(db, memberId, "x/y.md", fileContent + "-sub");
            db.GuideMembers.Add(new GuideMember { GuideId = guideId, AssistantId = memberId });
            await db.SaveChangesAsync();

            db.Notebooks.Add(new Notebook
            {
                Id = notebookId,
                ProjectId = projectId,
                Title = "Notebook of the crewed guide",
                GuideId = guideId,
                Created = DateTime.UtcNow,
            });
            if (addUncrewedGuide)
            {
                var otherGuideId = Guid.NewGuid();
                db.Assistants.Add(new Assistant
                {
                    Id = otherGuideId,
                    Name = "Guide without the member",
                    Kind = AssistantKind.Guide,
                    IsActive = true,
                    Created = DateTime.UtcNow,
                });
                db.Notebooks.Add(new Notebook
                {
                    Id = Guid.NewGuid(),
                    ProjectId = projectId,
                    Title = "Notebook of the uncrewed guide",
                    GuideId = otherGuideId,
                    Created = DateTime.UtcNow,
                });
            }
            await db.SaveChangesAsync();
        }

        var root = NotebookRoot(projectId, notebookId);
        if (materializeAtCreation)
        {
            var safe = crewName.Replace(" ", "-").Replace("/", "-").Replace("\\", "-");
            WriteNotebookFile(root, $"Resources/crew-{safe}/notes.md", fileContent);
            WriteNotebookFile(root, "Output/notes.md", fileContent);
            if (includeStale)
            {
                WriteNotebookFile(root, $"Resources/crew-{safe}/gone.md", "gone");
                WriteNotebookFile(root, "Output/gone.md", "gone");
            }

            await using var db = new ApplicationDbContext(options);
            var row = new NotebookFile
            {
                NotebookId = notebookId,
                RelativePath = $"Resources/crew-{safe}/notes.md",
                FileSize = System.Text.Encoding.UTF8.GetByteCount(fileContent),
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = new string('0', 64),
                Created = DateTime.UtcNow,
            };
            row.GenerateDocumentId(notebookId);
            db.NotebookFiles.Add(row);
            if (includeStale)
            {
                var staleRow = new NotebookFile
                {
                    NotebookId = notebookId,
                    RelativePath = $"Resources/crew-{safe}/gone.md",
                    FileSize = 4,
                    LastModifiedUtc = DateTime.UtcNow,
                    FileHash = new string('0', 64),
                    Created = DateTime.UtcNow,
                };
                staleRow.GenerateDocumentId(notebookId);
                db.NotebookFiles.Add(staleRow);
            }
            await db.SaveChangesAsync();
        }

        return new Harness(options, projectId, memberId, notebookId, root, guideId);
    }

    [TestMethod]
    public async Task Sync_AssistantInCrew_WritesCrewNamespaceInCrewedGuideNotebooks()
    {
        var h = await SeedCrewAsync("crew-write", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Name.Should().Be("Assistant Notebook Files");
            result.Notebooks.Should().ContainSingle(n =>
                n.NotebookId == h.NotebookId && n.FilesWritten == 2 && n.FilesRemoved == 0);
        }

        var notes = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "notes.md");
        File.Exists(notes).Should().BeTrue();
        (await File.ReadAllTextAsync(notes)).Should().Be("crew-v1");

        // Subpath flattens inside the crew folder, like the creation path.
        var sub = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "y.md");
        File.Exists(sub).Should().BeTrue();

        var output = Path.Combine(h.NotebookRoot, "Output", "notes.md");
        if (OperatingSystem.IsLinux())
        {
            File.Exists(output).Should().BeTrue();
            (File.GetAttributes(output) & FileAttributes.ReparsePoint).Should().NotBe(0);
            (await File.ReadAllTextAsync(output)).Should().Be("crew-v1");
        }

        await using var verify = new ApplicationDbContext(h.Options);
        var rows = await verify.NotebookFiles
            .Where(f => f.NotebookId == h.NotebookId)
            .ToListAsync();
        rows.Select(f => f.RelativePath).Should()
            .BeEquivalentTo(new[] { "Resources/crew-Mia/notes.md", "Resources/crew-Mia/y.md" });
    }

    [TestMethod]
    public async Task Sync_AssistantOnlyTouchesNotebooksOfGuidesThatHaveItInCrew()
    {
        var h = await SeedCrewAsync("crew-scope", materializeAtCreation: false, addUncrewedGuide: true);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.NotebookId == h.NotebookId,
                "the notebook of the guide that does not have the assistant in crew is out of scope");
        }
    }

    [TestMethod]
    public async Task Sync_AssistantRemovesStaleFileFromOwnCrewFolderOnly()
    {
        var h = await SeedCrewAsync("crew-stale", includeStale: true);
        // A file in another crew folder and in the guide namespace: both must survive.
        WriteNotebookFile(h.NotebookRoot, "Resources/crew-Other/keep.md", "other");
        WriteNotebookFile(h.NotebookRoot, "Resources/keep-guide.md", "guide");

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 2 && n.FilesRemoved == 1);
        }

        var gone = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "gone.md");
        File.Exists(gone).Should().BeFalse();
        var goneOutput = Path.Combine(h.NotebookRoot, "Output", "gone.md");
        File.Exists(goneOutput).Should().BeFalse();

        File.Exists(Path.Combine(h.NotebookRoot, "Resources", "crew-Other", "keep.md")).Should().BeTrue();
        File.Exists(Path.Combine(h.NotebookRoot, "Resources", "keep-guide.md")).Should().BeTrue();

        await using var verify = new ApplicationDbContext(h.Options);
        (await verify.NotebookFiles.AnyAsync(f =>
            f.RelativePath == "Resources/crew-Mia/gone.md")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Sync_GuideSyncNeverTouchesCrewAssistantNamespace()
    {
        // Notebook materialized from the crew seed (crew folder on disk), then the host guide
        // gets its own file. The guide sync must sweep only the top-level namespace.
        var h = await SeedCrewAsync("guide-vs-crew", materializeAtCreation: true);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            AddCodeInterpreterFile(db, h.HostGuideId!.Value, "guide.py", "guide-v1");
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.HostGuideId!.Value);
            result.Notebooks.Should().ContainSingle(n => n.FilesWritten == 1 && n.FilesRemoved == 0);
        }

        File.Exists(Path.Combine(h.NotebookRoot, "Resources", "guide.py")).Should().BeTrue();
        var crewFile = Path.Combine(h.NotebookRoot, "Resources", "crew-Mia", "notes.md");
        File.Exists(crewFile).Should().BeTrue();
        (await File.ReadAllTextAsync(crewFile)).Should().Be("crew-v1");
    }

    [TestMethod]
    public async Task Sync_AssistantWithNoCrewGuides_ReturnsEmptyListNotFailure()
    {
        var h = await SeedCrewAsync("crew-empty", materializeAtCreation: false);

        await using (var db = new ApplicationDbContext(h.Options))
        {
            var memberships = await db.GuideMembers.ToListAsync();
            db.GuideMembers.RemoveRange(memberships);
            await db.SaveChangesAsync();

            var result = await ServiceFor(h, db).SyncNotebookFilesAsync(h.GuideId);
            result.Notebooks.Should().BeEmpty();
        }
    }
}
