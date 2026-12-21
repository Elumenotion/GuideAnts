using FluentAssertions;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Services.Indexing;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.BackgroundJobs;

[TestClass]
public sealed class IndexMarkdownShadowHandlerTests
{
    [TestMethod]
    public async Task IndexNotebookMarkdownShadowHandler_Skips_when_shadow_not_ready()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-nb-shadow-{Guid.NewGuid():N}");
        var indexer = new Mock<IHybridIndexer>();
        var handler = new IndexNotebookMarkdownShadowHandler(
            NullLogger<IndexNotebookMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options),
            indexer.Object,
            BackgroundJobTestHelpers.CreateConfiguration(Path.GetTempPath()));

        var result = await handler.HandleAsync(new IndexNotebookMarkdownShadowJob(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        indexer.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task IndexContentMarkdownShadowHandler_Skips_when_shadow_not_ready()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-content-shadow-{Guid.NewGuid():N}");
        var indexer = new Mock<IHybridIndexer>();
        var handler = new IndexContentMarkdownShadowHandler(
            NullLogger<IndexContentMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options),
            indexer.Object,
            BackgroundJobTestHelpers.CreateConfiguration(Path.GetTempPath()));

        var result = await handler.HandleAsync(new IndexContentMarkdownShadowJob(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        indexer.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task IndexAssistantFileMarkdownShadowHandler_Skips_when_shadow_not_ready()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-assistant-shadow-{Guid.NewGuid():N}");
        var indexer = new Mock<IHybridIndexer>();
        var handler = new IndexAssistantFileMarkdownShadowHandler(
            NullLogger<IndexAssistantFileMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options),
            indexer.Object,
            BackgroundJobTestHelpers.CreateConfiguration(Path.GetTempPath()));

        var result = await handler.HandleAsync(new IndexAssistantFileMarkdownShadowJob(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        indexer.VerifyNoOtherCalls();
    }

    // ----- Indexer throws (e.g. the embeddings provider rejects the key): the shadow must say so for the file page. -----

    private const string ProviderError = "Response status code does not indicate success: 401 (Unauthorized).";

    /// <summary>A markdown shadow file that exists on disk, so the handler reaches the indexer.</summary>
    private static string CreateShadowFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"index-shadow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "shadow.md");
        File.WriteAllText(path, "# hello");
        return path;
    }

    private static void ShouldBeRetryableWithProviderError(JobExecutionResult result)
    {
        result.IsSuccess.Should().BeFalse();
        result.FailureClass.Should().Be(JobFailureClass.RetryableTransient);
        result.ErrorMessage.Should().Be(ProviderError);
    }

    [TestMethod]
    public async Task IndexContentMarkdownShadowHandler_IndexerThrows_RecordsErrorOnShadowAndStaysRetryable()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-content-throw-{Guid.NewGuid():N}");
        var path = CreateShadowFile();
        var versionId = await SeedContentShadowAsync(options, path);
        var indexer = new Mock<IHybridIndexer>();
        indexer.Setup(i => i.IndexContentFileAsync(versionId, It.IsAny<Guid>(), path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(ProviderError));
        var handler = new IndexContentMarkdownShadowHandler(NullLogger<IndexContentMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options), indexer.Object, BackgroundJobTestHelpers.CreateConfiguration(Path.GetDirectoryName(path)!));

        ShouldBeRetryableWithProviderError(await handler.HandleAsync(new IndexContentMarkdownShadowJob(versionId), CancellationToken.None));

        await using var db = new ApplicationDbContext(options);
        var shadow = await db.ContentFileMarkdownShadows.SingleAsync();
        shadow.IsIndexed.Should().BeFalse();
        shadow.ErrorMessage.Should().Be(ProviderError);
    }

    [TestMethod]
    public async Task IndexNotebookMarkdownShadowHandler_IndexerThrows_RecordsErrorOnShadowAndStaysRetryable()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-nb-throw-{Guid.NewGuid():N}");
        var path = CreateShadowFile();
        Guid fileId;
        await using (var db = new ApplicationDbContext(options))
        {
            var (projectId, notebookId) = await BackgroundJobTestHelpers.SeedProjectNotebookAsync(db);
            var file = new NotebookFile { NotebookId = notebookId, RelativePath = "a.md", FileSize = 1, FileHash = "h", LastModifiedUtc = DateTime.UtcNow };
            file.GenerateDocumentId(notebookId);
            db.NotebookFiles.Add(file);
            db.NotebookFileMarkdownShadows.Add(new NotebookFileMarkdownShadow
            {
                OriginalNotebookFileId = file.Id, ContentHash = "h", StoragePath = path, FileSize = 1,
                Status = MarkdownExtractionStatus.Completed, IsIndexed = true
            });
            await db.SaveChangesAsync();
            fileId = file.Id;
        }
        var indexer = new Mock<IHybridIndexer>();
        indexer.Setup(i => i.IndexNotebookFileAsync(fileId, It.IsAny<Guid>(), It.IsAny<Guid>(), path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(ProviderError));
        var handler = new IndexNotebookMarkdownShadowHandler(NullLogger<IndexNotebookMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options), indexer.Object, BackgroundJobTestHelpers.CreateConfiguration(Path.GetDirectoryName(path)!));

        ShouldBeRetryableWithProviderError(await handler.HandleAsync(new IndexNotebookMarkdownShadowJob(fileId), CancellationToken.None));

        await using var check = new ApplicationDbContext(options);
        var shadow = await check.NotebookFileMarkdownShadows.SingleAsync();
        shadow.IsIndexed.Should().BeFalse();
        shadow.ErrorMessage.Should().Be(ProviderError);
    }

    [TestMethod]
    public async Task IndexAssistantFileMarkdownShadowHandler_IndexerThrows_RecordsErrorOnShadowAndStaysRetryable()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-assistant-throw-{Guid.NewGuid():N}");
        var path = CreateShadowFile();
        var fileId = Guid.NewGuid();
        await using (var db = new ApplicationDbContext(options))
        {
            var assistant = new Assistant { Id = Guid.NewGuid(), Kind = AssistantKind.Assistant };
            db.Assistants.Add(assistant);
            db.AssistantFiles.Add(new AssistantFile { Id = fileId, AssistantId = assistant.Id, RelativePath = "kb/a.md" });
            db.AssistantFileMarkdownShadows.Add(new AssistantFileMarkdownShadow
            {
                OriginalAssistantFileId = fileId, ContentHash = "h", StoragePath = path, FileSize = 1,
                Status = MarkdownExtractionStatus.Completed, IsIndexed = true
            });
            await db.SaveChangesAsync();
        }
        var indexer = new Mock<IHybridIndexer>();
        indexer.Setup(i => i.IndexAssistantFileAsync(fileId, It.IsAny<Guid>(), path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(ProviderError));
        var handler = new IndexAssistantFileMarkdownShadowHandler(NullLogger<IndexAssistantFileMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options), indexer.Object, BackgroundJobTestHelpers.CreateConfiguration(Path.GetDirectoryName(path)!));

        ShouldBeRetryableWithProviderError(await handler.HandleAsync(new IndexAssistantFileMarkdownShadowJob(fileId), CancellationToken.None));

        await using var check = new ApplicationDbContext(options);
        var shadow = await check.AssistantFileMarkdownShadows.SingleAsync();
        shadow.IsIndexed.Should().BeFalse();
        shadow.ErrorMessage.Should().Be(ProviderError);
    }

    [TestMethod]
    public async Task IndexContentMarkdownShadowHandler_IndexerThrowsAndShadowSaveFails_StillReturnsOriginalError()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-content-savefail-{Guid.NewGuid():N}");
        var path = CreateShadowFile();
        var versionId = await SeedContentShadowAsync(options, path);
        var indexer = new Mock<IHybridIndexer>();
        indexer.Setup(i => i.IndexContentFileAsync(versionId, It.IsAny<Guid>(), path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(ProviderError));
        var handler = new IndexContentMarkdownShadowHandler(NullLogger<IndexContentMarkdownShadowHandler>.Instance,
            new SaveFailingFactory(options), indexer.Object, BackgroundJobTestHelpers.CreateConfiguration(Path.GetDirectoryName(path)!));

        ShouldBeRetryableWithProviderError(await handler.HandleAsync(new IndexContentMarkdownShadowJob(versionId), CancellationToken.None));
    }

    [TestMethod]
    public async Task IndexContentMarkdownShadowHandler_CancelledDuringIndexing_LeavesShadowUntouched()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"index-content-cancel-{Guid.NewGuid():N}");
        var path = CreateShadowFile();
        var versionId = await SeedContentShadowAsync(options, path);
        using var cts = new CancellationTokenSource();
        var indexer = new Mock<IHybridIndexer>();
        indexer.Setup(i => i.IndexContentFileAsync(versionId, It.IsAny<Guid>(), path, It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); return Task.FromException(new OperationCanceledException(cts.Token)); });
        var handler = new IndexContentMarkdownShadowHandler(NullLogger<IndexContentMarkdownShadowHandler>.Instance,
            BackgroundJobTestHelpers.CreateFactory(options), indexer.Object, BackgroundJobTestHelpers.CreateConfiguration(Path.GetDirectoryName(path)!));

        var result = await handler.HandleAsync(new IndexContentMarkdownShadowJob(versionId), cts.Token);

        // Shutdown is not a file problem: no error is written for the file page.
        result.FailureClass.Should().Be(JobFailureClass.RetryableTransient);
        await using var db = new ApplicationDbContext(options);
        var shadow = await db.ContentFileMarkdownShadows.SingleAsync();
        shadow.IsIndexed.Should().BeTrue();
        shadow.ErrorMessage.Should().BeNull();
    }

    private static async Task<Guid> SeedContentShadowAsync(DbContextOptions<ApplicationDbContext> options, string path)
    {
        await using var db = new ApplicationDbContext(options);
        var file = new ContentFile { FileName = "a.pdf", Path = "a.pdf", RelativePath = "a.pdf", FileSize = 1, ContentType = "application/pdf", ProjectId = Guid.NewGuid() };
        file.GenerateDocumentId();
        var version = new ContentFileVersion
        {
            Id = Guid.NewGuid(), ContentFileId = file.Id, VersionNumber = 1, FileName = "a.pdf", Path = "a.pdf",
            RelativePath = "a.pdf", FileSize = 1, ContentType = "application/pdf"
        };
        db.ContentFiles.Add(file);
        db.ContentFileVersions.Add(version);
        // Previously indexed: a failed re-index must flip the flag back so the file page shows the problem.
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            OriginalContentFileVersionId = version.Id, ContentHash = "h", StoragePath = path, FileSize = 1,
            Status = MarkdownExtractionStatus.Completed, IsIndexed = true
        });
        await db.SaveChangesAsync();
        return version.Id;
    }

    private sealed class SaveFailingContext(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            throw new DbUpdateException("database unavailable");
    }

    private sealed class SaveFailingFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new SaveFailingContext(options);
    }
}
