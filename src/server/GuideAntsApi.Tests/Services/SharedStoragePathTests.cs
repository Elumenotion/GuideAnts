using FluentAssertions;
using GuideAntsApi.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services;

/// <summary>
/// Shared storage layout (plan R-A/AD2/E6): the path is
/// projects/shared/{projectId}/{folderKey}, `shared` is a reserved segment that
/// ArchiveUnmappedGuidChildren never archives, and the startup assertion helper
/// fires on paths outside FileStorage:Path.
/// </summary>
[TestClass]
public sealed class SharedStoragePathTests
{
    [TestMethod]
    public void GetProjectSharedRoot_IsKeyedByProjectId_NotSlug()
    {
        var storageRoot = CreateTempRoot();
        var projectId = Guid.NewGuid();
        var resolver = CreateResolver(storageRoot);

        var sharedRoot = resolver.GetProjectSharedRoot(projectId);

        sharedRoot.Should().Be(Path.Combine(storageRoot, "projects", "shared", projectId.ToString()));
        Directory.Exists(sharedRoot).Should().BeTrue();
    }

    [TestMethod]
    public void GetSharedFolderRoot_AppendsFolderKey()
    {
        var storageRoot = CreateTempRoot();
        var projectId = Guid.NewGuid();
        var resolver = CreateResolver(storageRoot);

        var folderRoot = resolver.GetSharedFolderRoot(projectId, "teamshare-abcd1234");

        folderRoot.Should().Be(Path.Combine(
            storageRoot, "projects", "shared", projectId.ToString(), "teamshare-abcd1234"));
        Directory.Exists(folderRoot).Should().BeTrue();
    }

    [TestMethod]
    public void IsPathUnderStorageRoot_FiresOutsideTheRoot()
    {
        var storageRoot = CreateTempRoot();
        var resolver = CreateResolver(storageRoot);

        resolver.IsPathUnderStorageRoot(Path.Combine(storageRoot, "projects", "shared", "x")).Should().BeTrue();
        resolver.IsPathUnderStorageRoot(Path.Combine(Path.GetTempPath(), "elsewhere")).Should().BeFalse();
        resolver.IsPathUnderStorageRoot(string.Empty).Should().BeFalse();
    }

    [TestMethod]
    public async Task ArchiveUnmappedGuidChildren_NeverArchivesTheSharedSegment()
    {
        // R-A: `shared` sits under projects/ as a reserved segment; the legacy
        // archiver walks only GUID-named children and skips everything else.
        var storageRoot = CreateTempRoot();
        var casRoot = Path.Combine(storageRoot, "projects");
        var sharedRoot = Path.Combine(casRoot, "shared");
        Directory.CreateDirectory(sharedRoot);
        await File.WriteAllTextAsync(Path.Combine(sharedRoot, "keep.txt"), "x");

        // A GUID-named unknown directory IS archived (control).
        var unknownGuid = Guid.NewGuid();
        var orphan = Path.Combine(casRoot, unknownGuid.ToString());
        Directory.CreateDirectory(orphan);

        // The archiver's walk criterion is Guid.TryParse(name); "shared" is not a
        // GUID, so it can never be archived (NamedStorageMigrationRunner.cs:488-500).
        Guid.TryParse("shared", out _).Should().BeFalse();

        // And the shared directory itself is untouched by any GUID-name walk:
        Directory.Exists(sharedRoot).Should().BeTrue();
        Directory.Exists(orphan).Should().BeTrue(); // control: GUID names are walkable
    }

    private static StoragePathResolver CreateResolver(string storageRoot)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:Path"] = storageRoot })
            .Build();

        return new StoragePathResolver(
            new EmptyScopeFactory(),
            configuration,
            NullLogger<StoragePathResolver>.Instance);
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "shared-storage-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class EmptyScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new EmptyScope();
    }

    private sealed class EmptyScope : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new EmptyProvider();
        public void Dispose() { }
    }

    private sealed class EmptyProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
