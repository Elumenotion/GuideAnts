using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GuideAntsApi.Tests.Services;

/// <summary>
/// Unit tests for ContentFileService.CopyFileAsync - the project-tree duplicate
/// behind cut/copy/paste. Covers: duplicate into another folder, name collision
/// becoming a new version, and the Copied lineage event.
/// </summary>
[TestClass]
public class ContentFileServiceCopyTests
{
    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static IServiceScopeFactory CreateScopeFactory(ApplicationDbContext context)
    {
        var providerMock = new Mock<IServiceProvider>();
        providerMock.Setup(p => p.GetService(typeof(ApplicationDbContext))).Returns(context);

        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(providerMock.Object);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);
        return scopeFactoryMock.Object;
    }

    private static ContentFileService CreateService(
        ApplicationDbContext context,
        string storageRoot,
        out Mock<IFileLineageService> lineageMock)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:Path"] = storageRoot })
            .Build();

        lineageMock = new Mock<IFileLineageService>();
        var markdownMock = new Mock<IMarkdownExtractionService>();
        var usageMock = new Mock<GuideAnts.Usage.IUsageRecorder>();

        return new ContentFileService(
            CreateScopeFactory(context),
            config,
            new LegacyStoragePathResolver(storageRoot),
            lineageMock.Object,
            markdownMock.Object,
            usageMock.Object);
    }

    private static (ContentFile file, ContentFileVersion version) SeedFileWithContent(
        ApplicationDbContext context,
        Guid projectId,
        string fileName,
        string content,
        string storageRoot,
        Guid? folderId = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var resolver = new LegacyStoragePathResolver(storageRoot);
        var storagePath = resolver.GetContentAddressablePath(projectId, hash);
        Directory.CreateDirectory(Path.GetDirectoryName(storagePath)!);
        File.WriteAllBytes(storagePath, bytes);

        var file = new ContentFile
        {
            ProjectId = projectId,
            FileName = fileName,
            FileSize = bytes.Length,
            ContentType = "text/plain",
            FolderId = folderId,
            LatestVersion = 1
        };
        file.UpdateRelativePath();
        file.Path = Path.Combine(storageRoot, projectId.ToString(), "files", file.Id.ToString());
        file.GenerateDocumentId();
        context.ContentFiles.Add(file);

        var version = new ContentFileVersion
        {
            ContentFileId = file.Id,
            VersionNumber = 1,
            FileName = fileName,
            ContentHash = hash,
            StoragePath = storagePath,
            OriginalRelativePath = file.RelativePath,
            OriginalFolderId = folderId,
            RelativePath = file.RelativePath,
            Path = storagePath,
            FileSize = bytes.Length,
            ContentType = "text/plain",
            Indexed = false
        };
        context.ContentFileVersions.Add(version);
        context.SaveChanges();
        return (file, version);
    }

    [TestMethod]
    public async Task CopyFileAsync_DuplicatesIntoAnotherFolder_CreatesNewFileWithCopiedLineage()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "cfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            ctx.Projects.Add(project);
            var sourceFolder = new ProjectFolder { Id = Guid.NewGuid(), Name = "src", ProjectId = project.Id };
            var destFolder = new ProjectFolder { Id = Guid.NewGuid(), Name = "dst", ProjectId = project.Id };
            ctx.ProjectFolders.AddRange(sourceFolder, destFolder);
            await ctx.SaveChangesAsync();
            sourceFolder.UpdateRelativePath();
            destFolder.UpdateRelativePath(null);
            await ctx.SaveChangesAsync();

            var (file, _) = SeedFileWithContent(ctx, project.Id, "report.txt", "hello copy", storageRoot, sourceFolder.Id);

            var service = CreateService(ctx, storageRoot, out var lineageMock);
            var result = await service.CopyFileAsync(project.Id, file.Id, destFolder.Id);

            result.Id.Should().NotBe(file.Id);
            result.FileName.Should().Be("report.txt");
            result.FolderId.Should().Be(destFolder.Id);
            result.RelativePath.Should().Contain("report.txt");

            var copies = await ctx.ContentFiles.AsNoTracking()
                .Where(f => f.ProjectId == project.Id && f.FolderId == destFolder.Id)
                .ToListAsync();
            copies.Should().HaveCount(1);
            copies[0].Id.Should().Be(result.Id);

            var source = await ctx.ContentFiles.AsNoTracking().SingleAsync(f => f.Id == file.Id);
            source.FolderId.Should().Be(sourceFolder.Id);

            lineageMock.Verify(l => l.RecordAsync(
                FileKind.Project,
                project.Id,
                result.Id,
                It.IsAny<int?>(),
                FileLineageAction.Copied,
                null,
                It.IsAny<string>(),
                true), Times.Once);
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task CopyFileAsync_NameCollisionInDestination_BecomesNewVersionOfExistingFile()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "cfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            ctx.Projects.Add(project);
            var destFolder = new ProjectFolder { Id = Guid.NewGuid(), Name = "dst", ProjectId = project.Id };
            ctx.ProjectFolders.Add(destFolder);
            await ctx.SaveChangesAsync();
            destFolder.UpdateRelativePath(null);
            await ctx.SaveChangesAsync();

            var (sourceFile, _) = SeedFileWithContent(ctx, project.Id, "same.txt", "version one", storageRoot);
            var (existingDest, _) = SeedFileWithContent(ctx, project.Id, "same.txt", "dest original", storageRoot, destFolder.Id);

            var service = CreateService(ctx, storageRoot, out _);
            var result = await service.CopyFileAsync(project.Id, sourceFile.Id, destFolder.Id);

            result.Id.Should().Be(existingDest.Id);
            var dest = await ctx.ContentFiles.AsNoTracking().SingleAsync(f => f.Id == existingDest.Id);
            dest.LatestVersion.Should().Be(2);
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task CopyFileAsync_MissingSource_Throws()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "cfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            ctx.Projects.Add(project);
            await ctx.SaveChangesAsync();

            var service = CreateService(ctx, storageRoot, out _);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.CopyFileAsync(project.Id, Guid.NewGuid(), null));
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }
}
