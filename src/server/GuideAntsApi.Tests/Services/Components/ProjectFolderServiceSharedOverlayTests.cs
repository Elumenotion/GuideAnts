using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Components;

/// <summary>
/// Project tree shared overlay (plan §15 R7): shared working folders render as
/// first-class root nodes with IsShared/SharedFolderId/SharedStatus and
/// deterministic shared-salted virtual ids.
/// </summary>
[TestClass]
public sealed class ProjectFolderServiceSharedOverlayTests
{
    [TestMethod]
    public async Task GetFolderTreeAsync_SharedFolder_RendersAsSharedRootNode()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();

        try
        {
            await using var db = CreateContext();
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });

            var folderId = Guid.NewGuid();
            db.SharedWorkingFolders.Add(new SharedWorkingFolder
            {
                Id = folderId,
                ProjectId = projectId,
                Name = "TeamShare",
                FolderKey = "teamshare-" + folderId.ToString("N")[..8],
                Status = SharedWorkingFolderStatus.Active,
                CreatedByUserId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();

            // Materialize the contents directory with one file so the scan sees it.
            var resolver = new LegacyStoragePathResolver(storageRoot);
            var contentsRoot = resolver.GetSharedFolderRoot(projectId, "teamshare-" + folderId.ToString("N")[..8]);
            await File.WriteAllTextAsync(Path.Combine(contentsRoot, "notes.md"), "# notes");

            var service = CreateService(db, storageRoot);

            var tree = await service.GetFolderTreeAsync(projectId);

            var sharedNode = tree.SubFolders.Should().ContainSingle(f => f.IsShared).Subject;
            sharedNode.Name.Should().Be("TeamShare");
            sharedNode.SharedFolderId.Should().Be(folderId);
            sharedNode.SharedStatus.Should().Be(SharedWorkingFolderStatus.Active);
            sharedNode.Files.Should().ContainSingle(f => f.FileName == "notes.md");

            // Deterministic virtual ids (AD4): stable across calls.
            var tree2 = await service.GetFolderTreeAsync(projectId);
            var sharedNode2 = tree2.SubFolders.Single(f => f.IsShared);
            sharedNode2.Id.Should().Be(sharedNode.Id);
            sharedNode2.Files.Single().Id.Should().Be(sharedNode.Files.Single().Id);
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task ListHostMountLevelAsync_SharedLeaf_ReturnsSharedChildren()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();

        try
        {
            await using var db = CreateContext();
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });

            var folderId = Guid.NewGuid();
            db.SharedWorkingFolders.Add(new SharedWorkingFolder
            {
                Id = folderId,
                ProjectId = projectId,
                Name = "TeamShare",
                FolderKey = "teamshare-" + folderId.ToString("N")[..8],
                Status = SharedWorkingFolderStatus.Active,
                CreatedByUserId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();

            var resolver = new LegacyStoragePathResolver(storageRoot);
            var contentsRoot = resolver.GetSharedFolderRoot(projectId, "teamshare-" + folderId.ToString("N")[..8]);
            Directory.CreateDirectory(Path.Combine(contentsRoot, "sub"));
            await File.WriteAllTextAsync(Path.Combine(contentsRoot, "a.md"), "a");
            await File.WriteAllTextAsync(Path.Combine(contentsRoot, "sub", "b.md"), "b");

            var service = CreateService(db, storageRoot);

            var listing = await service.ListHostMountLevelAsync(projectId, "TeamShare");

            listing.Should().NotBeNull();
            listing!.Files.Should().ContainSingle(f => f.FileName == "a.md");
            listing.Files.Single().IsLinked.Should().BeTrue();
            listing.Folders.Should().ContainSingle(d => d.Name == "sub");
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task GetMountedFileContentAsync_SharedChild_ResolvesFromDisk()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();

        try
        {
            await using var db = CreateContext();
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });

            var folderId = Guid.NewGuid();
            db.SharedWorkingFolders.Add(new SharedWorkingFolder
            {
                Id = folderId,
                ProjectId = projectId,
                Name = "TeamShare",
                FolderKey = "teamshare-" + folderId.ToString("N")[..8],
                Status = SharedWorkingFolderStatus.Active,
                CreatedByUserId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();

            var resolver = new LegacyStoragePathResolver(storageRoot);
            var contentsRoot = resolver.GetSharedFolderRoot(projectId, "teamshare-" + folderId.ToString("N")[..8]);
            await File.WriteAllTextAsync(Path.Combine(contentsRoot, "report.md"), "shared content");

            var service = CreateService(db, storageRoot);

            var result = await service.GetMountedFileContentAsync(projectId, "TeamShare/report.md");
            result.Should().NotBeNull();

            using var reader = new StreamReader(result!.Value.Stream);
            (await reader.ReadToEndAsync()).Should().Be("shared content");
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task DeleteMountedEntryAsync_SharedChild_DeletesBytes()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();

        try
        {
            await using var db = CreateContext();
            db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });

            var folderId = Guid.NewGuid();
            db.SharedWorkingFolders.Add(new SharedWorkingFolder
            {
                Id = folderId,
                ProjectId = projectId,
                Name = "TeamShare",
                FolderKey = "teamshare-" + folderId.ToString("N")[..8],
                Status = SharedWorkingFolderStatus.Active,
                CreatedByUserId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();

            var resolver = new LegacyStoragePathResolver(storageRoot);
            var contentsRoot = resolver.GetSharedFolderRoot(projectId, "teamshare-" + folderId.ToString("N")[..8]);
            var target = Path.Combine(contentsRoot, "doomed.md");
            await File.WriteAllTextAsync(target, "x");

            var service = CreateService(db, storageRoot);

            var ok = await service.DeleteMountedEntryAsync(projectId, "TeamShare/doomed.md");

            // D1: delete deletes.
            ok.Should().BeTrue();
            File.Exists(target).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    private static ProjectFolderService CreateService(ApplicationDbContext db, string storageRoot)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:Path"] = storageRoot })
            .Build();

        var scopeFactory = new SingleContextScopeFactory(db);
        return new ProjectFolderService(scopeFactory, configuration, new LegacyStoragePathResolver(storageRoot), NullLogger<ProjectFolderService>.Instance);
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pfs_shared_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class SingleContextScopeFactory(ApplicationDbContext db) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new SingleScope(db);
    }

    private sealed class SingleScope(ApplicationDbContext db) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new SingleProvider(db);
        public void Dispose() { }
    }

    private sealed class SingleProvider(ApplicationDbContext db) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ApplicationDbContext) ? db : null;
    }
}
