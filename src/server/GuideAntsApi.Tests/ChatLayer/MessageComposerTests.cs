using AntRunner.Chat;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling.AssistantDefinitions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GuideAntsApi.Tests.ChatLayer;

[TestClass]
public sealed class MessageComposerTests
{
    private static VisionAttachment Attachment(string path = "data/plot.png", string caption = "A line chart", string tool = "GetImageForInspection")
        => new($"data:image/png;base64,AA", caption, path, tool);

    [TestMethod]
    public void SingleAttachment_ProducesAssistantBridgeThenUserAttachment()
    {
        var (bridge, attachment) = MessageComposer.ComposeAttachmentSequence([Attachment()]);

        bridge.Role.Should().Be(ChatRole.Assistant);
        bridge.IsSynthetic.Should().BeTrue();
        bridge.Content.Should().ContainSingle().Which.IsText.Should().BeTrue();
        bridge.GetText().Should().Contain("GetImageForInspection").And.Contain("retrieved image");
        // the path lives in the attachment caption, not the bridge
        attachment.Content[0].Text!.Should().Contain("data/plot.png");

        attachment.Role.Should().Be(ChatRole.User);
        attachment.IsSynthetic.Should().BeTrue();
        // caption text first, then exactly one image part
        attachment.Content.Should().HaveCount(2);
        attachment.Content[0].IsText.Should().BeTrue();
        attachment.Content[1].IsImage.Should().BeTrue();
        attachment.Content[1].ImageUrl!.Url.Should().StartWith("data:image/png;base64,");
    }

    [TestMethod]
    public void BatchOfTwoAttachments_ShareOneBridgeAndOneUserMessage()
    {
        var (bridge, attachment) = MessageComposer.ComposeAttachmentSequence(
        [
            Attachment("a.png", "first image"),
            Attachment("b.png", "second image", tool: "OtherTool")
        ]);

        bridge.GetText().Should().Contain("2 retrieved images").And.Contain("GetImageForInspection").And.Contain("OtherTool");
        // caption + 2 image parts
        attachment.Content.Should().HaveCount(3);
        attachment.Content.Where(c => c.IsImage).Should().HaveCount(2);
    }

    [TestMethod]
    public void BatchOfFourAttachments_ShareOneBridgeAndOneUserMessage()
    {
        var (bridge, attachment) = MessageComposer.ComposeAttachmentSequence(
        [
            Attachment("a.png", "first"),
            Attachment("b.png", "second"),
            Attachment("c.png", "third"),
            Attachment("d.png", "fourth")
        ]);

        bridge.GetText().Should().Contain("4 retrieved images").And.Contain("GetImageForInspection");
        // caption + 4 image parts
        attachment.Content.Should().HaveCount(5);
        attachment.Content.Where(c => c.IsImage).Should().HaveCount(4);
        // every caption line keeps its provenance
        attachment.Content[0].Text!.Should().Contain("a.png").And.Contain("b.png").And.Contain("c.png").And.Contain("d.png");
    }

    [TestMethod]
    public void Caption_FramesImagesAsToolOutputNotUserInput()
    {
        var caption = MessageComposer.BuildAttachmentCaption([Attachment(caption: "inspecting plot")]);

        caption.Should().Contain("not new user input");
        caption.Should().Contain("data/plot.png");
        caption.Should().Contain("retrieved by GetImageForInspection");
        caption.Should().Contain("inspecting plot");
    }

    [TestMethod]
    public void EmptyAttachments_Throws()
    {
        Assert.ThrowsExactly<ArgumentException>(() => MessageComposer.ComposeAttachmentSequence([]));
    }

    [TestMethod]
    public void SyntheticFactory_SetsFlagsAndExistingConstructorsDefaultToFalse()
    {
        var synthetic = ChatMessage.Synthetic(ChatRole.Assistant, [new ChatContent("hi")]);
        synthetic.IsSynthetic.Should().BeTrue();

        var normal = new ChatMessage(ChatRole.User, "hello");
        normal.IsSynthetic.Should().BeFalse();

        var toolMessage = new ChatMessage("call_1", "fn", [new ChatContent("ok")]);
        toolMessage.IsSynthetic.Should().BeFalse();
        toolMessage.ToolCallId.Should().Be("call_1");
    }

    [TestMethod]
    public void VisionToolResult_HoldsOutputAndAttachments()
    {
        var result = new VisionToolResult
        {
            Output = "tool result text (no image bytes here)",
            Attachments = [Attachment(caption: "why")]
        };

        result.Output.Should().NotContain("base64");
        result.Attachments.Should().ContainSingle().Which.Caption.Should().Be("why");
    }
    [TestMethod]
    public void Downgrade_ReplacesImagePartsWithPathLabels_KeepsCaptionAndFlag()
    {
        var (bridge, attachment) = MessageComposer.ComposeAttachmentSequence([Attachment()]);
        var list = new List<ChatMessage> { bridge, attachment, new ChatMessage(ChatRole.Assistant, "looked at it") };

        MessageComposer.DowngradeSyntheticImageMessages(list);

        var downgraded = list[1];
        downgraded.IsSynthetic.Should().BeTrue();
        downgraded.Role.Should().Be(ChatRole.User);
        downgraded.Content.Should().HaveCount(2);
        // caption text part is unchanged
        downgraded.Content[0].IsText.Should().BeTrue();
        downgraded.Content[0].Text.Should().Contain("data/plot.png");
        // image part degraded to the replay-shape label
        downgraded.Content[1].IsText.Should().BeTrue();
        downgraded.Content[1].Text.Should().Be("Attachment: data/plot.png");
        // bridge and the model's response are untouched
        list[0].Content.Should().ContainSingle().Which.IsText.Should().BeTrue();
        list[2].IsSynthetic.Should().BeFalse();
        list[2].Content.Should().ContainSingle().Which.Text.Should().Be("looked at it");
    }

    [TestMethod]
    public void Downgrade_IsIdempotent_AndLeavesNonSyntheticImagesAlone()
    {
        var (_, attachment) = MessageComposer.ComposeAttachmentSequence([Attachment()]);
        var userImage = new ChatMessage(ChatRole.User,
            [new ChatContent("my chart"), new ChatContent(new ChatImageUrl("data:image/png;base64,AA"))]);
        var list = new List<ChatMessage> { attachment, userImage };

        MessageComposer.DowngradeSyntheticImageMessages(list);
        MessageComposer.DowngradeSyntheticImageMessages(list);

        list[0].Content.Should().NotContain(c => c.IsImage);
        list[0].Content.Should().ContainSingle(c => c.IsText && c.Text == "Attachment: data/plot.png");
        // non-synthetic message with an image is never modified
        userImage.Content[1].IsImage.Should().BeTrue();
        userImage.Content[1].ImageUrl!.Url.Should().Be("data:image/png;base64,AA");
    }

    [TestMethod]
    public void Downgrade_NoImages_IsNoOp()
    {
        var list = new List<ChatMessage>
        {
            new ChatMessage(ChatRole.User, "plain"),
            ChatMessage.Synthetic(ChatRole.User, [new ChatContent("caption only")])
        };

        var reference = list[1];
        MessageComposer.DowngradeSyntheticImageMessages(list);

        ReferenceEquals(list[1], reference).Should().BeTrue();
    }
    [TestMethod]
    public void BuildDegradedImageLabel_UsesSourcePathVerbatim_WithoutTransformation()
    {
        // The label is the path the model used to retrieve the image, untransformed:
        // no CWD-relative prefixing, no run-folder prefix, no Output/ stripping.
        MessageComposer.BuildDegradedImageLabel("data/plot.png").Should().Be("Attachment: data/plot.png");
        MessageComposer.BuildDegradedImageLabel("Output/x.png").Should().Be("Attachment: Output/x.png");
        MessageComposer.BuildDegradedImageLabel("Runs/abc123DEFG/y.png").Should().Be("Attachment: Runs/abc123DEFG/y.png");
        MessageComposer.BuildDegradedImageLabel(null).Should().Be("Attachment: image");
        MessageComposer.BuildDegradedImageLabel("  ").Should().Be("Attachment: image");
    }
}
