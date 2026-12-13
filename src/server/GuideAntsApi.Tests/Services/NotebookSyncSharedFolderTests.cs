using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.Services.Components.Sync;

namespace GuideAntsApi.Tests.Services;

/// <summary>
/// Sync isolation for shared working folders (plan §15 R6/R-E): the sync enumerator
/// never descends into a registered shared root, so no NotebookFiles row can be
/// created for content under a shared root (R-E). The registry is schema-v1 and
/// unchanged — shared entries are ordinary registry entries.
/// </summary>
[TestClass]
public sealed class NotebookSyncSharedFolderTests
{
    [TestMethod]
    public void EnumerateSyncableRelativePaths_SkipsRegisteredSharedRoot()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tempRoot = CreateTempDirectory();
        try
        {
            var notebookRoot = Path.Combine(tempRoot, "notebook");
            var sharedContents = Path.Combine(tempRoot, "shared-contents");
            Directory.CreateDirectory(notebookRoot);
            Directory.CreateDirectory(sharedContents);

            File.WriteAllText(Path.Combine(notebookRoot, "local.txt"), "local");
            File.WriteAllText(Path.Combine(sharedContents, "shared-secret.txt"), "shared bytes");

            var linkPath = Path.Combine(notebookRoot, "TeamShare");
            Directory.CreateSymbolicLink(linkPath, sharedContents);

            // The shared root is registered exactly like a host mount (schema v1).
            WriteMountsRegistry(notebookRoot, "TeamShare");

            var paths = NotebookSyncFileEnumerator.EnumerateSyncableRelativePaths(notebookRoot);

            // R6: the enumerator never descends into the registered shared root.
            paths.Should().Contain("local.txt");
            paths.Should().NotContain(p => p.StartsWith("TeamShare/", StringComparison.OrdinalIgnoreCase));
            paths.Should().NotContain("TeamShare");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [TestMethod]
    public void IsUnderRegisteredMount_SharedRootPath_IsTrue()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tempRoot = CreateTempDirectory();
        try
        {
            var notebookRoot = Path.Combine(tempRoot, "notebook");
            var sharedContents = Path.Combine(tempRoot, "shared-contents");
            Directory.CreateDirectory(notebookRoot);
            Directory.CreateDirectory(sharedContents);
            Directory.CreateSymbolicLink(Path.Combine(notebookRoot, "TeamShare"), sharedContents);
            WriteMountsRegistry(notebookRoot, "TeamShare");

            // R-E: the reconciler's IsUnderRegisteredMount recognizes shared roots, so
            // stale DB rows under them are removed without touching bytes.
            NotebookSyncFileEnumerator.IsUnderRegisteredMount("TeamShare/file.md", notebookRoot).Should().BeTrue();
            NotebookSyncFileEnumerator.IsUnderRegisteredMount("TeamShare", notebookRoot).Should().BeTrue();
            NotebookSyncFileEnumerator.IsUnderRegisteredMount("other/file.md", notebookRoot).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    private static void WriteMountsRegistry(string notebookRoot, string linkRelativePath)
    {
        var mountId = Guid.NewGuid();
        var registry = new
        {
            schemaVersion = 1,
            mounts = new[]
            {
                new
                {
                    mountId = mountId.ToString(),
                    leafName = Path.GetFileName(linkRelativePath),
                    linkRelativePath,
                    containerSourcePath = $"/app/ContentFiles/projects/shared/test/{mountId:N}",
                    writable = true
                }
            }
        };

        var metadataDir = Path.Combine(notebookRoot, ".guideants");
        Directory.CreateDirectory(metadataDir);
        File.WriteAllText(
            Path.Combine(metadataDir, "mounts.json"),
            JsonSerializer.Serialize(registry));
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb_sync_shared_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static bool CanCreateDirectorySymlinks()
    {
        var baseDir = CreateTempDirectory();
        var targetDir = Path.Combine(baseDir, "target");
        var linkDir = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);

        try
        {
            Directory.CreateSymbolicLink(linkDir, targetDir);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(linkDir)) Directory.Delete(linkDir);
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir);
                if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            }
            catch
            {
                // best effort
            }
        }
    }
}
