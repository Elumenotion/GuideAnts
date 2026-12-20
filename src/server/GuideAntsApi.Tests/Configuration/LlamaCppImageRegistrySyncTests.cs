using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GuideAntsApi.Tests.Configuration;

// docker/build/lib/llama-cpp-images.ini is the single source of truth for the
// upstream llama.cpp server base image per backend. The CI workflow cannot read
// the ini natively (build-push-action takes literal build-args), so this test
// fails the build if the workflow's GA_LLAMA_CPP_IMAGE values drift from it.
[TestClass]
public sealed class LlamaCppImageRegistrySyncTests
{
    private static readonly Regex BuildArgRegex = new(
        @"GA_LLAMA_CPP_IMAGE=(ghcr\.io/ggml-org/llama\.cpp:[\w.\-]+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex IniEntryRegex = new(
        @"^(cpu|cuda13|rocm|slim|vulkan|spark)\s*=\s*(ghcr\.io/ggml-org/llama\.cpp:\S+)\s*$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [TestMethod]
    public void WorkflowBuildArgsMatchIniRegistry()
    {
        var repoRoot = FindRepositoryRoot();
        var iniPath = Path.Combine(repoRoot, "docker", "build", "lib", "llama-cpp-images.ini");
        var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "publish-guideants-ai-images.yml");
        Assert.IsTrue(File.Exists(iniPath), $"Missing registry file: {iniPath}");
        Assert.IsTrue(File.Exists(workflowPath), $"Missing workflow file: {workflowPath}");

        var iniImages = IniEntryRegex.Matches(File.ReadAllText(iniPath))
            .Cast<Match>()
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.AreEqual(6, iniImages.Count);

        var workflowImages = BuildArgRegex.Matches(File.ReadAllText(workflowPath))
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.IsTrue(workflowImages.Count > 0, "Workflow contains no GA_LLAMA_CPP_IMAGE build-args.");

        var knownImages = new HashSet<string>(iniImages.Values);
        foreach (var image in workflowImages)
        {
            Assert.IsTrue(
                knownImages.Contains(image),
                $"Workflow build-arg '{image}' is not defined in {iniPath}. Update the ini (single source of truth) and re-sync the workflow.");
        }
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "docker", "build", "lib")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root (docker/build/lib not found).");
    }
}
