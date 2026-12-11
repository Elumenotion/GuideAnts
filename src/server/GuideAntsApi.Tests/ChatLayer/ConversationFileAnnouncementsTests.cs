using AntRunner.Chat;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Refactor plan v2, 6.2(2): ConversationFileAnnouncements.ClaimFresh claim-once semantics.
/// Each test uses a unique conversation Guid so the static Announced dictionary cannot
/// leak state across tests.
/// </summary>
[TestClass]
public sealed class ConversationFileAnnouncementsTests
{
    [TestMethod]
    public void ClaimFresh_SamePathClaimedOnce_AcrossTwoCalls()
    {
        var conversationId = Guid.NewGuid();

        var first = ConversationFileAnnouncements.ClaimFresh(
            conversationId, ["notes.md"], []);
        var second = ConversationFileAnnouncements.ClaimFresh(
            conversationId, ["notes.md"], []);

        first.FreshNew.Should().ContainSingle().Which.Should().Be("notes.md");
        second.FreshNew.Should().BeEmpty("a claimed path is never announced twice");
    }

    [TestMethod]
    public void ClaimFresh_SecondConversation_Unaffected()
    {
        var firstConversation = Guid.NewGuid();
        var secondConversation = Guid.NewGuid();

        ConversationFileAnnouncements.ClaimFresh(firstConversation, ["notes.md"], []);
        var second = ConversationFileAnnouncements.ClaimFresh(secondConversation, ["notes.md"], []);

        second.FreshNew.Should().ContainSingle().Which.Should().Be("notes.md",
            "announcement state is per conversation");
    }

    [TestMethod]
    public void ClaimFresh_DedupeIsCaseSensitive_PreservingHeadBehavior()
    {
        // HEAD (ThreadRun.cs:46 + :2090-2092) used the default ordinal comparer, so
        // "Notes.MD" and "notes.md" were two distinct claims. The extraction preserves
        // that exactly; plan v2 S4.21's "OrdinalIgnoreCase" parenthetical was wrong
        // about HEAD. If case-insensitivity is ever wanted, it is a behavior change.
        var conversationId = Guid.NewGuid();

        var first = ConversationFileAnnouncements.ClaimFresh(
            conversationId, ["Notes.MD"], []);
        var second = ConversationFileAnnouncements.ClaimFresh(
            conversationId, ["notes.md"], []);

        first.FreshNew.Should().ContainSingle().Which.Should().Be("Notes.MD");
        second.FreshNew.Should().ContainSingle().Which.Should().Be("notes.md",
            "different casing is a different path under the ordinal comparer HEAD used");
    }

    [TestMethod]
    public void ClaimFresh_EmptyInputs_YieldEmptyResult()
    {
        var result = ConversationFileAnnouncements.ClaimFresh(Guid.NewGuid(), [], []);

        result.FreshNew.Should().BeEmpty();
        result.FreshModified.Should().BeEmpty();
    }

    [TestMethod]
    public void ClaimFresh_NewAndModifiedShareTheClaimSet()
    {
        var conversationId = Guid.NewGuid();

        ConversationFileAnnouncements.ClaimFresh(conversationId, ["a.txt"], []);
        var second = ConversationFileAnnouncements.ClaimFresh(conversationId, [], ["a.txt"]);

        second.FreshModified.Should().BeEmpty(
            "a path announced as new is not re-announced as modified");
    }
}
