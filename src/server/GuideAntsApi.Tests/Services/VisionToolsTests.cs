using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using FluentAssertions;
using GuideAntsApi.Services;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.Tests.Services;

[TestClass]
[DoNotParallelize] // VisionTools holds a process-global service provider
public sealed class VisionToolsTests : IDisposable
{
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid NotebookId = Guid.NewGuid();

    private readonly string _notebookRoot =
        Path.Combine(Path.GetTempPath(), $"vision-tools-{Guid.NewGuid():N}");

    /// <summary>Minimal PNG magic bytes; the tool sniffs the header, not the extension.</summary>
    private static byte[] Png(int padding = 4) =>
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }
            .Concat(new byte[padding]).ToArray();

    private sealed class StubResolver : IStoragePathResolver
    {
        private readonly string _root;
        public StubResolver(string root) => _root = root;
        public string GetStorageRoot() => _root;
        public string GetProjectRootPath(Guid projectId) => Path.Combine(_root, "..", projectId.ToString());
        public string GetNotebookRootPath(Guid projectId, Guid notebookId) => _root;
        public string GetContainerNotebookRootPath(Guid projectId, Guid notebookId) => _root;
        public string GetContentAddressablePath(Guid projectId, string contentHash) => Path.Combine(_root, "cas", contentHash);
        public string GetProjectMarkdownShadowPath(Guid projectId, string contentHash) => Path.Combine(_root, "shadow", contentHash);
        public string GetNotebookMarkdownShadowPath(Guid projectId, Guid notebookId, string contentHash) => Path.Combine(_root, "shadow", contentHash);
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

    private void Init()
    {
        Directory.CreateDirectory(_notebookRoot);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStoragePathResolver>(new StubResolver(_notebookRoot));
        VisionTools.InitializeServiceProvider(services.BuildServiceProvider());
    }

    private string Write(string relativePath, byte[] bytes)
    {
        var full = Path.Combine(_notebookRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    private static InvocationContext Context() => new(
        ProjectId,
        NotebookId,
        Guid.NewGuid(),
        OAuthUserAccessToken: null,
        ExternalAuthTokens: null);

    public void Dispose()
    {
        try { Directory.Delete(_notebookRoot, recursive: true); } catch { /* best effort */ }
    }

    [TestMethod]
    public async Task SinglePathOnDisk_ReturnsVisionToolResultWithDataUrl()
    {
        Init();
        var bytes = Png();
        Write("data/plot.png", bytes);

        var result = await VisionTools.GetImageForInspection(["data/plot.png"], Context());

        result.Output.Should().Contain("data/plot.png");
        result.Output.Should().NotContain(Convert.ToBase64String(bytes)); // bytes only in the attachment
        result.Attachments.Should().ContainSingle();
        var att = result.Attachments[0];
        att.DataUrl.Should().StartWith("data:image/png;base64,");
        att.SourcePath.Should().Be("data/plot.png");
        att.SourceTool.Should().Be("GetImageForInspection");
    }

    [TestMethod]
    public async Task FourPathsOnDisk_AllPresentedInRequestOrder()
    {
        Init();
        var bytes = Png();
        Write("a.png", bytes);
        Write("b.png", bytes);
        Write("c.png", bytes);
        Write("d.png", bytes);

        var result = await VisionTools.GetImageForInspection(["a.png", "b.png", "c.png", "d.png"], Context());

        result.Output.Should().NotContain("error");
        result.Attachments.Should().HaveCount(4);
        result.Attachments.Select(a => a.SourcePath).Should().BeEquivalentTo(["a.png", "b.png", "c.png", "d.png"],
            o => o.WithStrictOrdering());
        // The per-image cap is per image, so four in-cap images are all accepted.
        result.Output.Should().Contain("\"count\":4");
    }

    [TestMethod]
    public async Task MoreThanFourPaths_ReturnsErrorWithNoAttachments()
    {
        Init();

        var result = await VisionTools.GetImageForInspection(["a", "b", "c", "d", "e"], Context());

        result.Output.Should().Contain("maximum per call is 4");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task EmptyPaths_ReturnsError()
    {
        Init();

        var result = await VisionTools.GetImageForInspection([], Context());

        result.Output.Should().Contain("paths must contain one to 4 image paths");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task OnlyWhitespacePaths_ReturnsError()
    {
        Init();

        var result = await VisionTools.GetImageForInspection(["  "], Context());

        result.Output.Should().Contain("paths must contain one to 4 image paths");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task OneMissingPath_FailsWholeCallAndNamesTheBadPath()
    {
        Init();
        Write("data/plot.png", Png());

        var result = await VisionTools.GetImageForInspection(["data/plot.png", "data/nope.png"], Context());

        // All-or-nothing: the good image is NOT presented.
        result.Output.Should().Contain("No image file found at").And.Contain("data/nope.png");
        result.Output.Should().Contain("could not be retrieved");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task AllPathsMissing_FailsWholeCallAndNamesEveryBadPath()
    {
        Init();

        var result = await VisionTools.GetImageForInspection(["a.png", "b.png"], Context());

        result.Output.Should().Contain("a.png").And.Contain("b.png");
        result.Output.Should().Contain("2 of 2");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task TextFileWithImageExtension_FailsWholeCall()
    {
        Init();
        Write("data/plot.png", Png());
        Write("notes.png", System.Text.Encoding.UTF8.GetBytes("not actually a png"));

        var result = await VisionTools.GetImageForInspection(["data/plot.png", "notes.png"], Context());

        result.Output.Should().Contain("notes.png").And.Contain("is not a supported image");
        result.Output.Should().Contain("No images were presented");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task OversizeFileInBatch_FailsWholeCallWithPerImageCap()
    {
        Init();
        Write("data/plot.png", Png());
        Write("big.png", Png(padding: (int)VisionTools.MaxImageBytes));

        var result = await VisionTools.GetImageForInspection(["data/plot.png", "big.png"], Context());

        result.Output.Should().Contain("big.png").And.Contain("the maximum");
        result.Output.Should().Contain("None of the images were presented");
        result.Attachments.Should().BeEmpty();
    }

    [TestMethod]
    public async Task NewlyWrittenFile_IsReadWithoutAnyIndexRow()
    {
        // Regression: the tool used to resolve paths through the NotebookFiles table, so a file
        // created by run_python earlier in the same turn reported "No file found".
        Init();
        var bytes = Png();
        Write("Output/random-number-test.png", bytes);

        var result = await VisionTools.GetImageForInspection(["random-number-test.png"], Context());

        result.Output.Should().NotContain("error");
        result.Attachments.Should().ContainSingle().Which
            .DataUrl.Should().StartWith("data:image/png;base64,");
    }

    [TestMethod]
    public async Task BackslashPath_NormalizesToForwardSlash()
    {
        Init();
        Write("data/plot.png", Png());

        var result = await VisionTools.GetImageForInspection(["data\\plot.png"], Context());

        result.Attachments.Should().ContainSingle().Which.SourcePath.Should().Be("data/plot.png");
    }

    [TestMethod]
    public async Task TraversalPath_IsRejected()
    {
        Init();
        Write("data/plot.png", Png());

        var result = await VisionTools.GetImageForInspection(["../outside.png"], Context());

        result.Output.Should().Contain("No image file found");
        result.Attachments.Should().BeEmpty();
    }
}
