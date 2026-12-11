using AntRunner.ToolCalling.Functions;
using FluentAssertions;

namespace GuideAntsApi.Tests.Services;

[TestClass]
public sealed class DockerScriptWrappersTests
{
    // Mirrors the production failure: arguments sent as a JSON string whose content is
    // {"arguments": {"script": ...}} instead of raw script text.
    private static readonly string ScreenshotStylePayload =
        "{\"arguments\": {\"script\": \"from pathlib import Path\\nprint(1)\"}}";

    [TestMethod]
    public void RejectJsonScriptPayload_ObjectPayload_IsRejected()
    {
        var result = DockerScriptWrappers.RejectJsonScriptPayload(ScreenshotStylePayload);

        result.Should().NotBeNull();
        result!.ExitCode.Should().Be(1);
        result.StandardOutput.Should().BeEmpty();
        result.StandardError.Should().StartWith("ERROR:");
        result.StandardError.Should().Contain("Call this tool again");
    }

    [TestMethod]
    public void RejectJsonScriptPayload_ArrayPayload_IsRejected()
    {
        var result = DockerScriptWrappers.RejectJsonScriptPayload("[\"echo\", \"hi\"]");

        result.Should().NotBeNull();
        result!.ExitCode.Should().Be(1);
        result.StandardError.Should().StartWith("ERROR:");
    }

    [TestMethod]
    public void RejectJsonScriptPayload_LeadingWhitespaceBeforeObject_IsRejected()
    {
        var result = DockerScriptWrappers.RejectJsonScriptPayload("\n\t{\"script\": \"print(1)\"}");

        result.Should().NotBeNull();
        result!.ExitCode.Should().Be(1);
    }

    [TestMethod]
    public void RejectJsonScriptPayload_BashGroupingBraces_IsAllowed()
    {
        DockerScriptWrappers.RejectJsonScriptPayload("{ echo hi; }").Should().BeNull();
    }

    [TestMethod]
    public void RejectJsonScriptPayload_JsonFollowedByScriptText_IsAllowed()
    {
        DockerScriptWrappers.RejectJsonScriptPayload("{\"a\": 1}\necho done").Should().BeNull();
    }

    [TestMethod]
    public void RejectJsonScriptPayload_ValidScript_IsAllowed()
    {
        DockerScriptWrappers.RejectJsonScriptPayload("print(\"hello\")").Should().BeNull();
        DockerScriptWrappers.RejectJsonScriptPayload("#!/bin/bash\necho hi").Should().BeNull();
    }

    [TestMethod]
    public void RejectJsonScriptPayload_NullOrEmpty_IsAllowed()
    {
        DockerScriptWrappers.RejectJsonScriptPayload(null!).Should().BeNull();
        DockerScriptWrappers.RejectJsonScriptPayload(string.Empty).Should().BeNull();
        DockerScriptWrappers.RejectJsonScriptPayload("   ").Should().BeNull();
    }

    [TestMethod]
    public async Task RunPython_JsonWrappedPayload_ReturnsSteeringErrorWithoutExecuting()
    {
        // The static service provider is intentionally not initialized, so any attempt to
        // execute would throw InvalidOperationException rather than return a result.
        var result = await DockerScriptWrappers.RunPython(ScreenshotStylePayload);

        var typed = result.Should().BeAssignableTo<ScriptExecutionResult>().Subject;
        typed.ExitCode.Should().Be(1);
        typed.StandardError.Should().StartWith("ERROR: Rejected before execution");
    }

    [TestMethod]
    public async Task RunBash_JsonWrappedPayload_ReturnsSteeringErrorWithoutExecuting()
    {
        var result = await DockerScriptWrappers.RunBash("{\"echo\": \"hi\"}");

        var typed = result.Should().BeAssignableTo<ScriptExecutionResult>().Subject;
        typed.ExitCode.Should().Be(1);
        typed.StandardError.Should().StartWith("ERROR: Rejected before execution");
    }
}
