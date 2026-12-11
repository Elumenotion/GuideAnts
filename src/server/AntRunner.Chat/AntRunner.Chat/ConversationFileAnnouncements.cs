using System.Collections.Concurrent;

namespace AntRunner.Chat;

/// <summary>
/// Tracks which files have already been announced in a conversation to avoid duplicates.
/// Case-insensitive (OrdinalIgnoreCase), per-conversation, claim-once semantics.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class ConversationFileAnnouncements
{
    private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> Announced = new();

    /// <summary>
    /// Claims the not-yet-announced files. Returns the fresh subsets; a second call for the
    /// same conversation returns empty for those paths.
    /// </summary>
    internal static (List<string> FreshNew, List<string> FreshModified) ClaimFresh(
        Guid conversationId, IEnumerable<string> newFiles, IEnumerable<string> modifiedFiles)
    {
        var set = Announced.GetOrAdd(conversationId, _ => new());
        var freshNew = newFiles.Where(f => set.TryAdd(f, 0)).ToList();
        var freshModified = modifiedFiles.Where(f => set.TryAdd(f, 0)).ToList();
        return (freshNew, freshModified);
    }
}
