using AntRunner.Chat;
using AntRunner.ToolCalling.AssistantDefinitions;
using FluentAssertions;

namespace GuideAntsApi.Tests.Skills;

[TestClass]
public sealed class SkillTraceSourceTests
{
    [TestMethod]
    public void ResolveToolTraceSource_TagsSkillsTools()
    {
        ChatRunToolAdvertiser.ResolveToolTraceSource("skills_list").Should().Be("skills");
        ChatRunToolAdvertiser.ResolveToolTraceSource("skills_read").Should().Be("skills");
        ChatRunToolAdvertiser.ResolveToolTraceSource("WebSearch").Should().Be("guide");
    }

    [TestMethod]
    public void DiscoveryBlock_UsesTier1FieldsOnly()
    {
        var body = new string('X', 6000);
        var block = SkillDiscoveryBlockBuilder.BuildDiscoveryBlock(
        [
            new SkillDescriptor
            {
                Name = "large",
                Description = "Large skill",
                Locator = "skill://abc/large"
            }
        ]);

        block.Should().Contain("large");
        block.Should().NotContain(body);
    }
}
