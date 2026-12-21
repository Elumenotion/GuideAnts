using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Tests.BackgroundJobs.Notifications;

[TestClass]
public sealed class NotificationHelpersTests
{
    [TestMethod] public void Normalize_DifferentShadowPaths_AreEqual() =>
        NotificationErrorNormalizer.Normalize("Markdown shadow file missing at '/data/a/1.md'. Skipping indexing without retry.")
            .Should().Be(NotificationErrorNormalizer.Normalize("Markdown shadow file missing at '/data/b/2.md'. Skipping indexing without retry."));
    [TestMethod] public void Normalize_DifferentLeaseTimes_AreEqual() =>
        NotificationErrorNormalizer.Normalize("Job lease expired and max attempts reached at 2026-12-17T10:00:00.0000000Z")
            .Should().Be(NotificationErrorNormalizer.Normalize("Job lease expired and max attempts reached at 2026-12-18T09:30:12.5000000Z"));
    [TestMethod] public void Normalize_DifferentGuids_AreEqual() =>
        NotificationErrorNormalizer.Normalize($"ContentFileVersion {Guid.NewGuid()} not found")
            .Should().Be(NotificationErrorNormalizer.Normalize($"ContentFileVersion {Guid.NewGuid()} not found"));
    [TestMethod] public void Normalize_DifferentHttpErrors_Differ() =>
        NotificationErrorNormalizer.Normalize("401 Unauthorized").Should().NotBe(NotificationErrorNormalizer.Normalize("500 Internal Server Error"));
    [TestMethod] public void Normalize_Null_IsUnknownError() => NotificationErrorNormalizer.Normalize(null).Should().Be("Unknown error");
    [TestMethod] public void Normalize_WindowsAndUnixPaths_BecomePathToken()
    {
        NotificationErrorNormalizer.Normalize(@"cannot open C:\data\x.txt now").Should().Be("cannot open <path> now");
        NotificationErrorNormalizer.Normalize("cannot open /var/x/y.txt now").Should().Be("cannot open <path> now");
    }
    [TestMethod] public void Normalize_TruncatesTo500() =>
        NotificationErrorNormalizer.Normalize(new string('a', 900)).Should().HaveLength(500);
    [TestMethod] public void GroupKey_DiffersByAudience() =>
        NotificationGroupKey.Compute(NotificationCategory.FileFailure, NotificationAudience.Admins, NotificationWorkKind.Indexing, null, "x")
            .Should().NotBe(NotificationGroupKey.Compute(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, NotificationWorkKind.Indexing, null, "x"))
            .And.HaveLength(64);
    [TestMethod] public void Titles_GroupAndSingle()
    {
        NotificationTitles.ForFileFailure(NotificationWorkKind.Indexing, 200, "a.pdf").Should().Be("200 files couldn't be indexed for search");
        NotificationTitles.ForFileFailure(NotificationWorkKind.Extraction, 1, "a.pdf").Should().Be("a.pdf couldn't be read");
        NotificationTitles.ForFileFailure(NotificationWorkKind.Transcription, 1, "a.mp3").Should().Be("a.mp3 couldn't be transcribed");
        NotificationTitles.ForFileFailure(NotificationWorkKind.NotebookSync, 1, "N").Should().Be("Notebook N couldn't sync");
        NotificationTitles.ForFileFailure(NotificationWorkKind.NotebookSync, 3, "N").Should().Be("3 notebooks couldn't sync");
    }
    [TestMethod] public void Subjects_RoundTripThroughTryParseGuid()
    {
        var id = Guid.NewGuid();
        NotificationSubjects.TryParseGuid(NotificationSubjects.ContentFileVersion(id), out var prefix, out var parsed).Should().BeTrue();
        prefix.Should().Be("cfv");
        parsed.Should().Be(id);
        NotificationSubjects.TryParseGuid("embeddings-rebuild", out _, out _).Should().BeFalse();
    }
    [TestMethod] public void TryMap_DirectTextNotebookFile_IsIndexingOfNotebookFile()
    {
        var id = Guid.NewGuid();
        JobSubjectMap.TryMap("IndexDirectTextFile", JsonSerializer.Serialize(new IndexDirectTextFileJob(id, false)), out var s).Should().BeTrue();
        s.Should().Be(new JobSubject(NotificationWorkKind.Indexing, NotificationSubjects.NotebookFile(id), true, null));
    }
    [TestMethod] public void TryMap_ScheduledJob_CarriesStarter()
    {
        var id = Guid.NewGuid(); var user = Guid.NewGuid();
        JobSubjectMap.TryMap("ProjectScheduledJobExecution", JsonSerializer.Serialize(new ProjectScheduledJobExecutionJob(id, "Manual", user)), out var s).Should().BeTrue();
        s.Should().Be(new JobSubject(NotificationWorkKind.ScheduledJob, NotificationSubjects.ScheduledJob(id), false, user));
    }
    [TestMethod] public void TryMap_OldRebuildPayloadWithoutStarter_HasNullStarter()
    {
        JobSubjectMap.TryMap("RebuildEmbeddings", "{}", out var s).Should().BeTrue();
        s.StartedByUserId.Should().BeNull();
        s.SubjectKey.Should().Be(NotificationSubjects.EmbeddingsRebuild);
    }
    [TestMethod] public void TryMap_UnknownType_ReturnsFalse() => JobSubjectMap.TryMap("Test", "{}", out _).Should().BeFalse();
    [TestMethod] public void TryMap_BadPayload_ReturnsFalse() => JobSubjectMap.TryMap("SyncNotebook", "not json", out _).Should().BeFalse();

    [TestMethod] public void TryMap_OldScheduledJobPayloadWithoutStarter_HasNullStarter()
    {
        var id = Guid.NewGuid();
        JobSubjectMap.TryMap("ProjectScheduledJobExecution", $"{{\"ScheduledJobId\":\"{id}\",\"TriggeredBy\":\"Schedule\"}}", out var s).Should().BeTrue();
        s.StartedByUserId.Should().BeNull();
        s.SubjectKey.Should().Be(NotificationSubjects.ScheduledJob(id));
    }

    [TestMethod]
    public void TryMap_IsFileWork_TrueForFirstTenFalseForRest()
    {
        var g = Guid.NewGuid().ToString();
        var cases = new (string Type, string Json, bool IsFile)[]
        {
            ("ExtractContentVersionMarkdown", $"{{\"ContentFileVersionId\":\"{g}\"}}", true),
            ("TranscribeContentVersionMarkdown", $"{{\"ContentFileVersionId\":\"{g}\"}}", true),
            ("ExtractNotebookFileMarkdown", $"{{\"NotebookFileId\":\"{g}\"}}", true),
            ("TranscribeNotebookFileMarkdown", $"{{\"NotebookFileId\":\"{g}\"}}", true),
            ("ExtractAssistantFileMarkdown", $"{{\"AssistantFileId\":\"{g}\"}}", true),
            ("IndexContentMarkdownShadow", $"{{\"ContentFileVersionId\":\"{g}\"}}", true),
            ("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{g}\"}}", true),
            ("IndexAssistantFileMarkdownShadow", $"{{\"AssistantFileId\":\"{g}\"}}", true),
            ("IndexDirectTextFile", $"{{\"FileId\":\"{g}\",\"IsContentFile\":true}}", true),
            ("SyncNotebook", $"{{\"NotebookId\":\"{g}\"}}", true),
            ("RebuildEmbeddings", "{}", false),
            ("RetentionCleanup", $"{{\"PublishedGuideId\":\"{g}\"}}", false),
            ("ProjectScheduledJobExecution", $"{{\"ScheduledJobId\":\"{g}\",\"TriggeredBy\":\"Manual\"}}", false),
        };
        foreach (var c in cases)
        {
            JobSubjectMap.TryMap(c.Type, c.Json, out var s).Should().BeTrue(c.Type);
            s.IsFileWork.Should().Be(c.IsFile, c.Type);
        }
    }
}
