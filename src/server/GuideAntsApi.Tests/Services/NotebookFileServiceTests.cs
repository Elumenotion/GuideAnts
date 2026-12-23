using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using FluentAssertions;
using Moq;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Tests.TestUtils;
using GuideAntsApi.Services.Core;

namespace GuideAntsApi.Tests.Services;

[TestClass]
public class NotebookFileServiceTests
{
    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static IConfiguration CreateConfig(string storagePath, IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var dict = new Dictionary<string, string?> { ["FileStorage:Path"] = storagePath };
        if (overrides != null)
        {
            foreach (var kvp in overrides)
            {
                dict[kvp.Key] = kvp.Value;
            }
        }

        return new ConfigurationBuilder().AddInMemoryCollection(dict!).Build();
    }

    private static IFileLineageService CreateLineageMock() => Mock.Of<IFileLineageService>();

    private static IContentFileService CreateContentFileServiceMock() => Mock.Of<IContentFileService>();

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

    private static NotebookFileService CreateService(
        ApplicationDbContext ctx,
        string storagePath,
        IMarkdownExtractionService? markdownExtractionService = null,
        IReadOnlyDictionary<string, string?>? configOverrides = null)
    {
        var scopeFactory = CreateScopeFactory(ctx);
        var config = CreateConfig(storagePath, configOverrides);
        markdownExtractionService ??= Mock.Of<IMarkdownExtractionService>();

        var sync = NotebookFileSyncTestFactory.Create(scopeFactory);

        return new NotebookFileService(
            scopeFactory,
            config,
            sync,
            NullLogger<NotebookFileService>.Instance,
            CreateLineageMock(),
            CreateContentFileServiceMock(),
            markdownExtractionService);
    }

    private static IEnumerable<NotebookFileDto> EnumerateFilesRecursively(NotebookFolderTreeDto node)
    {
        foreach (var file in node.Files)
        {
            yield return file;
        }

        foreach (var folder in node.SubFolders)
        {
            foreach (var file in EnumerateFilesRecursively(folder))
            {
                yield return file;
            }
        }
    }

    [TestMethod]
    public async Task UploadFilesAsync_CreatesDbRowAndPhysicalFile()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);

            var bytes = System.Text.Encoding.UTF8.GetBytes("hello");
            var formFile = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "test.txt")
            {
                Headers = new HeaderDictionary(),
                ContentType = "text/plain"
            };

            var result = await svc.UploadFilesAsync(project.Id, notebook.Id, new FormFileCollection { formFile }, "");

            Assert.AreEqual(1, result.Count());
            Assert.AreEqual(1, ctx.NotebookFiles.Count());

            var physical = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString(), "test.txt");
            Assert.IsTrue(File.Exists(physical));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task UploadFilesAsync_SkipsMarkdownShadow_ForWireAttachmentUploads()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            // Strict mock: any CreateNotebookMarkdownShadowAsync/RetryNotebookExtractionAsync
            // call throws, so a green test proves doc intelligence was never queued for the
            // wire attachment - while a normal upload in the same call still gets its shadow.
            var markdown = new Mock<IMarkdownExtractionService>(MockBehavior.Strict);
            markdown
                .Setup(m => m.CreateNotebookMarkdownShadowAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) => new NotebookFileMarkdownShadow
                {
                    Id = Guid.NewGuid(),
                    OriginalNotebookFileId = id,
                    Status = MarkdownExtractionStatus.Pending
                });

            var svc = CreateService(ctx, tmpDir, markdown.Object);

            var bytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO0K2B0AAAAASUVORK5CYII=");
            var wireFile = new FormFile(new MemoryStream(bytes),0, bytes.Length, "file", "wire-image-abc.png")
            {
                Headers = new HeaderDictionary(),
                ContentType = "image/png"
            };
            var userFile = new FormFile(new MemoryStream(bytes),0, bytes.Length, "file", "photo.png")
            {
                Headers = new HeaderDictionary(),
                ContentType = "image/png"
            };

            await svc.UploadFilesAsync(
                project.Id,
                notebook.Id,
                new FormFileCollection { wireFile },
                GuideAntsApi.Services.Components.WireAttachmentPaths.AttachmentFolder);
            await svc.UploadFilesAsync(
                project.Id,
                notebook.Id,
                new FormFileCollection { userFile },
                "");

            ctx.NotebookFiles.Count().Should().Be(2);
            markdown.Verify(
                m => m.CreateNotebookMarkdownShadowAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
                Times.Once,
                "only the user-attached file may queue doc intelligence");
            markdown.Verify(
                m => m.CreateNotebookMarkdownShadowAsync(
                    It.Is<Guid>(g => g == ctx.NotebookFiles.Single(f => f.RelativePath.EndsWith("photo.png")).Id),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

 [TestMethod]
    public async Task CreateFolderAsync_CreatesDirectory()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var tree = await svc.CreateFolderAsync(project.Id, notebook.Id, "docs/sub");

            Assert.IsNotNull(tree);
            var folderPath = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString(), "docs", "sub");
            Assert.IsTrue(Directory.Exists(folderPath));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task DeleteAsync_RemovesFileAndDbRow()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);

            var filePath = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString(), "delete-me.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await File.WriteAllTextAsync(filePath, "to delete");

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "delete-me.txt",
                FileSize = new FileInfo(filePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var ok = await svc.DeleteAsync(project.Id, notebook.Id, "delete-me.txt");

            Assert.IsTrue(ok);
            Assert.IsFalse(File.Exists(filePath));
            Assert.AreEqual(0, ctx.NotebookFiles.Count());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task UploadFilesAsync_WhenExistingFileContentChanges_RequeuesMarkdownExtraction()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var markdown = new Mock<IMarkdownExtractionService>();
            markdown
                .Setup(m => m.CreateNotebookMarkdownShadowAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid notebookFileId, CancellationToken _) => new NotebookFileMarkdownShadow
                {
                    Id = Guid.NewGuid(),
                    OriginalNotebookFileId = notebookFileId,
                    Status = MarkdownExtractionStatus.Pending
                });
            markdown
                .Setup(m => m.RetryNotebookExtractionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid notebookFileId, CancellationToken _) => new NotebookFileMarkdownShadow
                {
                    Id = Guid.NewGuid(),
                    OriginalNotebookFileId = notebookFileId,
                    Status = MarkdownExtractionStatus.Pending
                });

            var svc = CreateService(ctx, tmpDir, markdown.Object);

            var firstBytes = System.Text.Encoding.UTF8.GetBytes("first");
            var firstFile = new FormFile(new MemoryStream(firstBytes), 0, firstBytes.Length, "file", "deck.pptx")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/vnd.openxmlformats-officedocument.presentationml.presentation"
            };

            await svc.UploadFilesAsync(project.Id, notebook.Id, new FormFileCollection { firstFile }, "");

            var notebookFileId = ctx.NotebookFiles.Single().Id;
            var secondBytes = System.Text.Encoding.UTF8.GetBytes("second");
            var secondFile = new FormFile(new MemoryStream(secondBytes), 0, secondBytes.Length, "file", "deck.pptx")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/vnd.openxmlformats-officedocument.presentationml.presentation"
            };

            await svc.UploadFilesAsync(project.Id, notebook.Id, new FormFileCollection { secondFile }, "");

            markdown.Verify(m => m.CreateNotebookMarkdownShadowAsync(notebookFileId, It.IsAny<CancellationToken>()), Times.Once);
            markdown.Verify(m => m.RetryNotebookExtractionAsync(notebookFileId, It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task UploadFilesAsync_SanitizesFileName_AndKeepsWriteUnderNotebookRoot()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var bytes = System.Text.Encoding.UTF8.GetBytes("hello");
            var formFile = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "../../evil.txt")
            {
                Headers = new HeaderDictionary(),
                ContentType = "text/plain"
            };

            var result = await svc.UploadFilesAsync(project.Id, notebook.Id, new FormFileCollection { formFile }, "uploads");

            Assert.AreEqual(1, result.Count());
            var dbFile = ctx.NotebookFiles.Single();
            Assert.AreEqual("uploads/evil.txt", dbFile.RelativePath);

            var expected = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString(), "uploads", "evil.txt");
            Assert.IsTrue(File.Exists(expected));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task GetFileContentStreamAsync_ResolvesCwdRelativeFilenameInRunsFolder()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            var runPath = Path.Combine(notebookRoot, "Runs", "ABC123");
            Directory.CreateDirectory(runPath);
            var filePath = Path.Combine(runPath, "friendly_duck.png");
            await File.WriteAllBytesAsync(filePath, [0x89, 0x50, 0x4E, 0x47]);

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "Runs/ABC123/friendly_duck.png",
                FileSize = new FileInfo(filePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.GetFileContentStreamAsync(project.Id, notebook.Id, "friendly_duck.png");

            Assert.AreEqual("image/png", result.contentType);
            await result.stream.DisposeAsync();
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task GetFileContentStreamAsync_AllowsLlmRelativePathResolution()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            var resourcesPath = Path.Combine(notebookRoot, "Resources");
            Directory.CreateDirectory(resourcesPath);
            var filePath = Path.Combine(resourcesPath, "image.png");
            await File.WriteAllTextAsync(filePath, "hello");

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "Resources/image.png",
                FileSize = new FileInfo(filePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.GetFileContentStreamAsync(project.Id, notebook.Id, "../Resources/image.png");

            Assert.AreEqual("image/png", result.contentType);
            using var reader = new StreamReader(result.stream);
            var content = await reader.ReadToEndAsync();
            Assert.AreEqual("hello", content);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task GetFolderTreeAsync_IncludesLinkedMountFilesWithoutDbRows()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);

            var mountId = Guid.NewGuid();
            var mountKey = HostFolderMountKeyDeriver.DeriveMountKey(mountId);
            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            var linkRoot = Path.Combine(notebookRoot, "LinkedRoot");
            Directory.CreateDirectory(Path.Combine(linkRoot, "docs"));
            await File.WriteAllTextAsync(Path.Combine(linkRoot, "docs", "guide.txt"), "hello from linked");

            ctx.HostFolderMounts.Add(new HostFolderMount
            {
                Id = mountId,
                ProjectId = project.Id,
                Scope = HostFolderMountScope.Notebook,
                NotebookId = notebook.Id,
                SourceKind = SourceKind.LocalPath,
                DisplayName = "LinkedRoot",
                LeafName = "LinkedRoot",
                MountKey = mountKey,
                SourceSpec = @"D:\linked\root",
                ContainerSourcePath = HostFolderMountKeyDeriver.DeriveContainerSourcePath(mountKey),
                Status = HostFolderMountStatus.Active,
                CreatedByUserId = Guid.NewGuid(),
                Links =
                [
                    new HostFolderMountLink
                    {
                        NotebookId = notebook.Id,
                        LinkRelativePath = "LinkedRoot",
                        LinkPhysicalPath = linkRoot,
                        Status = HostFolderMountLinkStatus.Linked
                    }
                ]
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var tree = await svc.GetFolderTreeAsync(project.Id, notebook.Id);

            tree.Should().NotBeNull();
            var linkedFolder = tree!.SubFolders.SingleOrDefault(f => f.RelativePath == "LinkedRoot");
            linkedFolder.Should().NotBeNull();
            linkedFolder!.SubFolders.Should().ContainSingle(f => f.RelativePath == "LinkedRoot/docs");
            linkedFolder.SubFolders.Single().Files.Should().ContainSingle(f =>
                f.RelativePath == "LinkedRoot/docs/guide.txt" && f.IsLinked);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task GetFolderTreeAsync_LinkedMountEnumeration_RespectsConfiguredMaxFiles()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);

            var mountId = Guid.NewGuid();
            var mountKey = HostFolderMountKeyDeriver.DeriveMountKey(mountId);
            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            var linkRoot = Path.Combine(notebookRoot, "LinkedRoot");
            Directory.CreateDirectory(Path.Combine(linkRoot, "docs"));
            await File.WriteAllTextAsync(Path.Combine(linkRoot, "docs", "a.txt"), "a");
            await File.WriteAllTextAsync(Path.Combine(linkRoot, "docs", "b.txt"), "b");
            await File.WriteAllTextAsync(Path.Combine(linkRoot, "docs", "c.txt"), "c");

            ctx.HostFolderMounts.Add(new HostFolderMount
            {
                Id = mountId,
                ProjectId = project.Id,
                Scope = HostFolderMountScope.Notebook,
                NotebookId = notebook.Id,
                SourceKind = SourceKind.LocalPath,
                DisplayName = "LinkedRoot",
                LeafName = "LinkedRoot",
                MountKey = mountKey,
                SourceSpec = @"D:\linked\root",
                ContainerSourcePath = HostFolderMountKeyDeriver.DeriveContainerSourcePath(mountKey),
                Status = HostFolderMountStatus.Active,
                CreatedByUserId = Guid.NewGuid(),
                Links =
                [
                    new HostFolderMountLink
                    {
                        NotebookId = notebook.Id,
                        LinkRelativePath = "LinkedRoot",
                        LinkPhysicalPath = linkRoot,
                        Status = HostFolderMountLinkStatus.Linked
                    }
                ]
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(
                ctx,
                tmpDir,
                configOverrides: new Dictionary<string, string?>
                {
                    ["FileStorage:LinkedMountTreeMaxFiles"] = "2",
                    ["FileStorage:LinkedMountTreeMaxDepth"] = "8",
                    ["FileStorage:LinkedMountTreeScanBudgetMs"] = "10000",
                    ["FileStorage:LinkedMountTreeCacheSeconds"] = "1"
                });
            var tree = await svc.GetFolderTreeAsync(project.Id, notebook.Id);

            tree.Should().NotBeNull();
            var linkedFiles = EnumerateFilesRecursively(tree!)
                .Where(f => f.IsLinked && f.RelativePath.StartsWith("LinkedRoot/", StringComparison.OrdinalIgnoreCase))
                .ToList();

            linkedFiles.Should().HaveCount(2);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task GetFileContentStreamAsync_ReturnsLinkedMountFile_WhenNoDbRecordExists()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);

            var mountId = Guid.NewGuid();
            var mountKey = HostFolderMountKeyDeriver.DeriveMountKey(mountId);
            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            var linkRoot = Path.Combine(notebookRoot, "LinkedRoot");
            Directory.CreateDirectory(Path.Combine(linkRoot, "docs"));
            await File.WriteAllTextAsync(Path.Combine(linkRoot, "docs", "guide.txt"), "hello from linked");

            ctx.HostFolderMounts.Add(new HostFolderMount
            {
                Id = mountId,
                ProjectId = project.Id,
                Scope = HostFolderMountScope.Notebook,
                NotebookId = notebook.Id,
                SourceKind = SourceKind.LocalPath,
                DisplayName = "LinkedRoot",
                LeafName = "LinkedRoot",
                MountKey = mountKey,
                SourceSpec = @"D:\linked\root",
                ContainerSourcePath = HostFolderMountKeyDeriver.DeriveContainerSourcePath(mountKey),
                Status = HostFolderMountStatus.Active,
                CreatedByUserId = Guid.NewGuid(),
                Links =
                [
                    new HostFolderMountLink
                    {
                        NotebookId = notebook.Id,
                        LinkRelativePath = "LinkedRoot",
                        LinkPhysicalPath = linkRoot,
                        Status = HostFolderMountLinkStatus.Linked
                    }
                ]
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.GetFileContentStreamAsync(project.Id, notebook.Id, "LinkedRoot/docs/guide.txt");

            result.contentType.Should().Be("text/plain");
            using var reader = new StreamReader(result.stream);
            (await reader.ReadToEndAsync()).Should().Be("hello from linked");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task CreateFolderAsync_ReturnsNull_WhenPathEscapesNotebookRoot()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.CreateFolderAsync(project.Id, notebook.Id, "../../outside");

            Assert.IsNull(result);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task DeleteAsync_ReturnsFalse_WhenPathEscapesNotebookRoot()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.DeleteAsync(project.Id, notebook.Id, "../../outside.txt");

            Assert.IsFalse(result);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task RenameAsync_ReturnsFalse_ForInvalidNewName()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            Directory.CreateDirectory(notebookRoot);
            var sourcePath = Path.Combine(notebookRoot, "source.txt");
            await File.WriteAllTextAsync(sourcePath, "hello");

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "source.txt",
                FileSize = new FileInfo(sourcePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.RenameAsync(project.Id, notebook.Id, "source.txt", "..");

            Assert.IsFalse(result);
            Assert.IsTrue(File.Exists(sourcePath));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task MoveAsync_ReturnsFalse_WhenDestinationEscapesNotebookRoot()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
            var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
            ctx.Projects.Add(project);
            ctx.Notebooks.Add(notebook);
            await ctx.SaveChangesAsync();

            var notebookRoot = Path.Combine(tmpDir, project.Id.ToString(), "notebooks", notebook.Id.ToString());
            Directory.CreateDirectory(notebookRoot);
            var sourcePath = Path.Combine(notebookRoot, "source.txt");
            await File.WriteAllTextAsync(sourcePath, "hello");

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "source.txt",
                FileSize = new FileInfo(sourcePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var svc = CreateService(ctx, tmpDir);
            var result = await svc.MoveAsync(project.Id, notebook.Id, "source.txt", "../../outside");

            Assert.IsFalse(result);
            Assert.IsTrue(File.Exists(sourcePath));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
