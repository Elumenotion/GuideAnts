using System.Reflection;
using System.Security.Cryptography;
using AntRunner.Chat;
using AntRunner.ToolCalling;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.Tests.Services.Components;

/// <summary>
/// Coverage for <see cref="NotebookFileChangeReporter"/>: the pure CWD path conversion across
/// private/published layouts, plus the filesystem-vs-database change detection (new/modified/
/// unchanged/temp-script-excluded). Uses a real temporary storage root and in-memory EF.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class NotebookFileChangeReporterTests
{
    [TestInitialize]
    public void ResetPathHelper()
    {
        // NotebookFileChangeReporter resolves the local working directory through the static
        // NotebookPathHelper provider. Clear it so tests use the deterministic legacy fallback.
        var helperType = typeof(NotebookDockerScriptService).Assembly
            .GetType("GuideAntsApi.Services.NotebookPathHelper", throwOnError: true)!;
        var method = helperType.GetMethod("InitializeServiceProvider", BindingFlags.Public | BindingFlags.Static)!;
        method.Invoke(null, [new ServiceCollection().BuildServiceProvider()]);
    }

    [TestMethod]
    public void ToCwdRelativePath_Private_StripsOutputPrefix()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Output/chart.png", isPublished: false, runId: null)
            .Should().Be("chart.png");
    }

    [TestMethod]
    public void ToCwdRelativePath_Private_NotebookRootFileGetsParentPrefix()
    {
        // Private CWD is Output/; a notebook-root file must be addressed via ../
        NotebookFileChangeReporter.ToCwdRelativePath("notes.txt", isPublished: false, runId: null)
            .Should().Be("../notes.txt");
    }

    [TestMethod]
    public void ToCwdRelativePath_Private_NestedNonOutputGetsParentPrefix()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Data/sub/file.csv", isPublished: false, runId: null)
            .Should().Be("../Data/sub/file.csv");
    }

    [TestMethod]
    public void ToCwdRelativePath_Published_FileInRunFolderReturnsFilename()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Runs/ABC123/out.png", isPublished: true, runId: "ABC123")
            .Should().Be("out.png");
    }

    [TestMethod]
    public void ToCwdRelativePath_Published_FileElsewhereGetsParentPrefix()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Output/shared.png", isPublished: true, runId: "ABC123")
            .Should().Be("../Output/shared.png");
    }

    [TestMethod]
    public void ToCwdRelativePath_Published_NullRunIdFallsBackToPrivateRules()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Output/x.png", isPublished: true, runId: null)
            .Should().Be("x.png");
    }

    [TestMethod]
    public void ToCwdRelativePath_NormalizesBackslashes()
    {
        NotebookFileChangeReporter.ToCwdRelativePath("Output\\nested\\file.txt", isPublished: false, runId: null)
            .Should().Be("nested/file.txt");
    }

    [TestMethod]
    public void ToCwdRelativePath_EmptyReturnedUnchanged()
    {
        NotebookFileChangeReporter.ToCwdRelativePath(string.Empty, isPublished: false, runId: null)
            .Should().Be(string.Empty);
    }

    [TestMethod]
    public async Task DetectChangesAsync_ReturnsEmpty_WhenNotebookRootMissing()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_DetectsNotebookRootFile_AsParentRelativePath()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        storage.OutputDir(projectId, notebookId); // ensure Output exists (CWD)
        File.WriteAllText(Path.Combine(storage.NotebookRoot(projectId, notebookId), "root-out.rttm"), "SPEAKER 1");

        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().Contain("../root-out.rttm");
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_IgnoresCacheArtifactPaths()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        var cacheDir = Path.Combine(outputDir, "models", ".cache", "huggingface");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(cacheDir, "CACHEDIR.TAG"), "Signature: 8a477f597d28d172789f06886806bc55");
        File.WriteAllText(Path.Combine(outputDir, "real-output.txt"), "ok");

        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().ContainSingle().Which.Should().Be("real-output.txt");
        newFiles.Should().NotContain(p => p.Contains(".cache", StringComparison.OrdinalIgnoreCase));
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public void GetDbRelativePaths_DropsExcludedArtifactPaths()
    {
        var output = new ChatRunOutput
        {
            NewFiles =
            [
                "real.txt",
                "models/.cache/huggingface/CACHEDIR.TAG",
            ]
        };

        var paths = NotebookFileChangeReporter.GetDbRelativePaths(output, isPublished: false, runId: null);

        paths.Should().ContainSingle().Which.Should().Be("Output/real.txt");
    }

    [TestMethod]
    public async Task DetectChangesAsync_DetectsNewFile_NotInDatabase()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        File.WriteAllText(Path.Combine(outputDir, "brand-new.txt"), "hello");

        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().ContainSingle().Which.Should().Be("brand-new.txt");
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_DetectsModifiedFile_WhenSizeOrTimestampDiffers()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        var filePath = Path.Combine(outputDir, "changed.txt");
        File.WriteAllText(filePath, "original");
        var originalInfo = new FileInfo(filePath);

        var provider = BuildProvider(storage.Root, projectId, notebookId, seed: ctx =>
        {
            ctx.NotebookFiles.Add(MakeFile(
                notebookId,
                "Output/changed.txt",
                originalInfo.Length,
                originalInfo.LastWriteTimeUtc,
                "STALEHASH"));
        });
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        File.WriteAllText(filePath, "updated content with different length");
        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().ContainSingle().Which.Should().Be("changed.txt");
    }

    [TestMethod]
    public async Task DetectChangesAsync_DetectsModifiedFile_WhenTimestampDiffersButSizeMatches()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        var filePath = Path.Combine(outputDir, "retouched.txt");
        File.WriteAllText(filePath, "same length!!");
        var info = new FileInfo(filePath);

        var provider = BuildProvider(storage.Root, projectId, notebookId, seed: ctx =>
        {
            // Same size, but an older last-write time than what is now on disk.
            ctx.NotebookFiles.Add(MakeFile(
                notebookId,
                "Output/retouched.txt",
                info.Length,
                info.LastWriteTimeUtc.AddHours(-1),
                "STALEHASH"));
        });
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().ContainSingle().Which.Should().Be("retouched.txt");
    }

    [TestMethod]
    public async Task DetectChangesAsync_DoesNotReport_WhenContentChangesButSizeAndTimestampMatch()
    {
        // Documents the intentional metadata-only tradeoff: an in-place content change that preserves
        // BOTH size and last-write time is not surfaced here. The authoritative hash-based sync catches
        // it; this reporter deliberately does not. Do not "fix" this by reintroducing hashing.
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        var filePath = Path.Combine(outputDir, "sneaky.txt");
        File.WriteAllText(filePath, "original");
        var info = new FileInfo(filePath);

        var provider = BuildProvider(storage.Root, projectId, notebookId, seed: ctx =>
        {
            ctx.NotebookFiles.Add(MakeFile(
                notebookId,
                "Output/sneaky.txt",
                info.Length,
                info.LastWriteTimeUtc,
                ComputeSha256(filePath)));
        });
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        // Overwrite with different content of identical length, then restore the original timestamp.
        File.WriteAllText(filePath, "modified");
        File.SetLastWriteTimeUtc(filePath, info.LastWriteTimeUtc);

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_IgnoresUnchangedFile()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        var filePath = Path.Combine(outputDir, "stable.txt");
        File.WriteAllText(filePath, "unchanged content");
        var info = new FileInfo(filePath);
        var hash = ComputeSha256(filePath);

        var provider = BuildProvider(storage.Root, projectId, notebookId, seed: ctx =>
        {
            ctx.NotebookFiles.Add(MakeFile(notebookId, "Output/stable.txt", info.Length, info.LastWriteTimeUtc, hash));
        });
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_ExcludesTempScriptFiles()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);
        // User deliverables often start with script_ — must NOT be treated as execute temps.
        File.WriteAllText(Path.Combine(outputDir, "script_01_story.md"), "# story");
        File.WriteAllText(Path.Combine(outputDir, "script_runner.py"), "print(1)");
        File.WriteAllText(Path.Combine(outputDir, $"{Guid.NewGuid():N}_script.py"), "print(2)");
        File.WriteAllText(Path.Combine(outputDir, "keep.txt"), "real output");

        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEquivalentTo(["keep.txt", "script_01_story.md", "script_runner.py"]);
        modifiedFiles.Should().BeEmpty();
        newFiles.Should().NotContain(f => f.EndsWith("_script.py", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task DetectChangesAsync_IgnoresOutputSymlinkProjectedFromResources()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var notebookRoot = storage.NotebookRoot(projectId, notebookId);
        var outputDir = storage.OutputDir(projectId, notebookId);

        var resourcesDir = Path.Combine(notebookRoot, "Resources", "crew-Slide-Shows");
        Directory.CreateDirectory(resourcesDir);
        var targetPath = Path.Combine(resourcesDir, "api.py");
        File.WriteAllText(targetPath, "print('hello')");

        var symlinkPath = Path.Combine(outputDir, "api.py");
        var relativeTarget = Path.Combine("..", "Resources", "crew-Slide-Shows", "api.py");
        if (!TryCreateFileSymlink(symlinkPath, relativeTarget))
        {
            Assert.Inconclusive("File symlink creation is not available in this environment.");
        }

        var resourceInfo = new FileInfo(targetPath);
        var provider = BuildProvider(storage.Root, projectId, notebookId, seed: ctx =>
        {
            ctx.NotebookFiles.Add(MakeFile(
                notebookId,
                "Resources/crew-Slide-Shows/api.py",
                resourceInfo.Length,
                resourceInfo.LastWriteTimeUtc,
                ComputeSha256(targetPath)));
        });
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEmpty();
        modifiedFiles.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DetectChangesAsync_IgnoresSymlinks_IncludingDanglingOnes()
    {
        using var storage = new TempStorage();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var outputDir = storage.OutputDir(projectId, notebookId);

        // Chromium-style singleton links: a dangling relative link whose target is a bare
        // identifier, and a dangling absolute link into a temp dir that does not exist.
        var danglingRelative = Path.Combine(outputDir, "SingletonCookie");
        var danglingAbsolute = Path.Combine(outputDir, "SingletonSocket");
        // A valid symlink to a real file elsewhere in the notebook - also not user content here.
        var realTarget = Path.Combine(storage.NotebookRoot(projectId, notebookId), "real-target.txt");
        File.WriteAllText(realTarget, "content");
        var validLink = Path.Combine(outputDir, "linked.txt");

        if (!TryCreateFileSymlink(danglingRelative, "14571364805828927742")
            || !TryCreateFileSymlink(danglingAbsolute, Path.Combine(Path.GetTempPath(), "no-such-dir-xyz", "SingletonSocket"))
            || !TryCreateFileSymlink(validLink, Path.Combine("..", "..", "..", "..", "..", "real-target.txt")))
        {
            Assert.Inconclusive("File symlink creation is not available in this environment.");
        }

        File.WriteAllText(Path.Combine(outputDir, "keep.txt"), "real output");

        var provider = BuildProvider(storage.Root, projectId, notebookId);
        var context = new InvocationContext(projectId, notebookId, Guid.NewGuid()) { IsPublished = false };

        var (newFiles, modifiedFiles) = await NotebookFileChangeReporter.DetectChangesAsync(provider, storage.Root, context);

        newFiles.Should().BeEquivalentTo(["keep.txt", "../real-target.txt"]);
        modifiedFiles.Should().BeEmpty();
        newFiles.Should().NotContain(f => f.Contains("Singleton", StringComparison.OrdinalIgnoreCase));
        newFiles.Should().NotContain(f => f.Contains("linked.txt", StringComparison.OrdinalIgnoreCase));
    }

    private static NotebookFile MakeFile(Guid notebookId, string relativePath, long size, DateTime lastModifiedUtc, string hash)
    {
        var file = new NotebookFile
        {
            Id = Guid.NewGuid(),
            NotebookId = notebookId,
            RelativePath = relativePath,
            FileSize = size,
            LastModifiedUtc = lastModifiedUtc,
            FileHash = hash
        };
        file.GenerateDocumentId(notebookId);
        return file;
    }

    private static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    private static bool TryCreateFileSymlink(string symlinkPath, string targetPath)
    {
        try
        {
            if (File.Exists(symlinkPath))
            {
                File.Delete(symlinkPath);
            }

            File.CreateSymbolicLink(symlinkPath, targetPath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static IServiceProvider BuildProvider(
        string storageRoot,
        Guid projectId,
        Guid notebookId,
        Action<ApplicationDbContext>? seed = null)
    {
        var dbName = $"reporter-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            ctx.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p", Created = DateTime.UtcNow  });
            ctx.Notebooks.Add(new Notebook { Id = notebookId, ProjectId = projectId, Title = "N", Slug = "n", Created = DateTime.UtcNow });
            seed?.Invoke(ctx);
            ctx.SaveChanges();
        }

        return provider;
    }

    private sealed class TempStorage : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "guideants-reporter-" + Guid.NewGuid().ToString("N"));

        public TempStorage() => Directory.CreateDirectory(Root);

        public string NotebookRoot(Guid projectId, Guid notebookId)
        {
            var dir = Path.Combine(Root, projectId.ToString(), "notebooks", notebookId.ToString());
            Directory.CreateDirectory(dir);
            return dir;
        }

        public string OutputDir(Guid projectId, Guid notebookId)
        {
            var dir = Path.Combine(NotebookRoot(projectId, notebookId), "Output");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
