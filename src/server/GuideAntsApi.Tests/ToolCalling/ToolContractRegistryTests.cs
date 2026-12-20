using System.Text.Json;
using AntRunner.Chat;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Attributes;
using AntRunner.ToolCalling.Functions;
using FluentAssertions;
using GuideAntsApi.Services;

namespace GuideAntsApi.Tests.ToolCalling;

[TestClass]
public sealed class ToolContractRegistryTests
{
    private static readonly string RunPythonMethodName = $"{typeof(DockerScriptWrappers).FullName}.RunPython";
    private static readonly string GetImageForInspectionMethodName = $"{typeof(VisionTools).FullName}.GetImageForInspection";

    [TestMethod]
    public void GenerateOpenApiSchema_ForVisionTool_EmitsArrayOfStringsForPaths()
    {
        ToolContractRegistry.RefreshContracts();

        var schemaJson = ToolContractRegistry.GenerateOpenApiSchema(GetImageForInspectionMethodName);
        using var doc = JsonDocument.Parse(schemaJson);
        var post = doc.RootElement
            .GetProperty("paths")
            .GetProperty(GetImageForInspectionMethodName)
            .GetProperty("post");

        post.GetProperty("operationId").GetString().Should().Be("GetImageForInspection");

        var requestSchema = post
            .GetProperty("requestBody")
            .GetProperty("content")
            .GetProperty("application_json")
            .GetProperty("schema");

        var properties = requestSchema.GetProperty("properties");
        properties.TryGetProperty("paths", out var paths).Should().BeTrue();
        paths.GetProperty("type").GetString().Should().Be("array");
        paths.GetProperty("items").GetProperty("type").GetString().Should().Be("string");

        // The hidden context parameter stays out of the schema.
        properties.TryGetProperty("context", out _).Should().BeFalse();

        var required = requestSchema.GetProperty("required").EnumerateArray()
            .Select(x => x.GetString())
            .ToArray();
        required.Should().ContainSingle().Which.Should().Be("paths");
    }

    [TestMethod]
    public void GetContract_ForAnnotatedMethod_ReturnsToolMetadataAndParameterAttributes()
    {
        ToolContractRegistry.RefreshContracts();

        var contract = ToolContractRegistry.GetContract(RunPythonMethodName);

        contract.RequiresNotebookContext.Should().BeTrue();
        contract.OAuthPolicy.Should().Be(OAuthPolicy.None);
        contract.ToolMetadata.Should().NotBeNull();
        contract.ToolMetadata!.OperationId.Should().Be("run_python");
        contract.ParameterMetadata.Should().ContainKey("arguments");
        contract.ParameterMetadata.Should().ContainKey("containerName");
        contract.ParameterMetadata.Should().ContainKey("scriptType");
        contract.ParameterMetadata["scriptType"].Hidden.Should().BeTrue();
        contract.ParameterMetadata.Should().ContainKey("context");
        contract.ParameterMetadata["context"].Hidden.Should().BeTrue();
    }

    [TestMethod]
    public void GetAllToolOperations_IncludesInvokeSubAgent_MappedToAgentMethod()
    {
        // R-4: ToolType must match the [Tool] operation id exactly for placeholder
        // expansion and builder registration.
        ToolContractRegistry.RefreshContracts();

        var operations = ToolContractRegistry.GetAllToolOperations();

        operations.Should().ContainKey("InvokeSubAgent");
        operations["InvokeSubAgent"].Should()
            .Be($"{typeof(Agent).FullName}.InvokeSubAgent");

        var contract = ToolContractRegistry.GetContract(operations["InvokeSubAgent"]);
        contract.RequiresNotebookContext.Should().BeTrue();
        contract.ToolMetadata!.OperationId.Should().Be("InvokeSubAgent");
    }

    [TestMethod]
    public void GenerateOpenApiSchema_ForInvokeSubAgent_ExposesOnlyInstructions()
    {
        ToolContractRegistry.RefreshContracts();

        var methodName = $"{typeof(Agent).FullName}.InvokeSubAgent";
        var schemaJson = ToolContractRegistry.GenerateOpenApiSchema(methodName);
        using var doc = JsonDocument.Parse(schemaJson);
        var post = doc.RootElement
            .GetProperty("paths")
            .GetProperty(methodName)
            .GetProperty("post");

        post.GetProperty("operationId").GetString().Should().Be("InvokeSubAgent");

        var requestSchema = post
            .GetProperty("requestBody")
            .GetProperty("content")
            .GetProperty("application_json")
            .GetProperty("schema");

        var properties = requestSchema.GetProperty("properties");
        properties.TryGetProperty("instructions", out _).Should().BeTrue();
        properties.TryGetProperty("context", out _).Should().BeFalse("the hidden context parameter stays out of the schema");

        // instructions has no [Parameter(Required = true)] and is a plain string, so the
        // registry's required list is empty; the schema still exposes it as the only property.
        var properties2 = requestSchema.GetProperty("properties").EnumerateObject()
            .Select(p => p.Name)
            .ToArray();
        properties2.Should().ContainSingle().Which.Should().Be("instructions");
    }

    [TestMethod]
    public void GetContract_ForUnknownMethod_ReturnsDefaultContract()
    {
        var contract = ToolContractRegistry.GetContract("Unknown.Namespace.Tool");

        contract.RequiresNotebookContext.Should().BeFalse();
        contract.OAuthPolicy.Should().Be(OAuthPolicy.None);
        contract.ToolMetadata.Should().BeNull();
        contract.ParameterMetadata.Should().BeEmpty();
    }

    [TestMethod]
    public void GenerateOpenApiSchema_ForRunPython_ExcludesHiddenParametersFromRequestSchema()
    {
        ToolContractRegistry.RefreshContracts();

        var schemaJson = ToolContractRegistry.GenerateOpenApiSchema(RunPythonMethodName);
        using var doc = JsonDocument.Parse(schemaJson);
        var post = doc.RootElement
            .GetProperty("paths")
            .GetProperty(RunPythonMethodName)
            .GetProperty("post");

        post.GetProperty("operationId").GetString().Should().Be("run_python");

        var requestSchema = post
            .GetProperty("requestBody")
            .GetProperty("content")
            .GetProperty("application_json")
            .GetProperty("schema");

        var properties = requestSchema.GetProperty("properties");
        properties.TryGetProperty("arguments", out _).Should().BeTrue();
        properties.TryGetProperty("containerName", out _).Should().BeTrue();
        properties.TryGetProperty("scriptType", out _).Should().BeFalse();
        properties.TryGetProperty("context", out _).Should().BeFalse();

        var required = requestSchema.GetProperty("required").EnumerateArray()
            .Select(x => x.GetString())
            .ToArray();
        required.Should().BeEmpty();
    }

    [TestMethod]
    public void GenerateOpenApiSchema_ExcludesRuntimeInjectedParameters()
    {
        ToolContractRegistry.RefreshContracts();

        foreach (var methodName in new[]
                 {
                     $"{typeof(SkillTools).FullName}.ReadSkill",
                     $"{typeof(Agent).FullName}.Invoke",
                     $"{typeof(ReadWebTools).FullName}.GetContentFromUrl",
                 })
        {
            var schemaJson = ToolContractRegistry.GenerateOpenApiSchema(methodName);
            using var doc = JsonDocument.Parse(schemaJson);
            var post = doc.RootElement
                .GetProperty("paths")
                .GetProperty(methodName)
                .GetProperty("post");

            var requestSchema = post
                .GetProperty("requestBody")
                .GetProperty("content")
                .GetProperty("application_json")
                .GetProperty("schema");

            var properties = requestSchema.GetProperty("properties");
            properties.TryGetProperty("cancellationToken", out _).Should().BeFalse($"schema for {methodName}");
            properties.TryGetProperty("context", out _).Should().BeFalse($"schema for {methodName}");
            properties.TryGetProperty("assistantDefinition", out _).Should().BeFalse($"schema for {methodName}");
        }
    }
}
