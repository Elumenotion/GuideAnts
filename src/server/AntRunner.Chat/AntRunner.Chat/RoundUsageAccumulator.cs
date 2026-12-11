using AntRunner.Chat.Abstractions;

namespace AntRunner.Chat;

/// <summary>
/// Accumulates per-round usage across a run's rounds.
/// Extracted from ThreadRun (refactor plan v2, step 1); has its own test file
/// (ThreadRunLastRoundUsageTests.cs) plus reflection-driven coverage in ThreadRunTests.
/// </summary>
internal static class RoundUsageAccumulator
{
    /// <summary>
    /// Carries the last-round prompt size onto a result whose Usage was built from a single response.
    /// </summary>
    internal static void CopyLastRoundUsage(UsageResponse? accumulatedUsage, ChatRunOutput runResults)
    {
        if (accumulatedUsage?.LastRoundPromptTokens == null) return;
        runResults.Usage ??= new UsageResponse();
        runResults.Usage.LastRoundPromptTokens = accumulatedUsage.LastRoundPromptTokens;
        runResults.Usage.LastRoundPromptChars = accumulatedUsage.LastRoundPromptChars;
    }

    internal static UsageResponse MergeRoundUsage(
        UsageResponse? accumulated, ChatCompletionUsage roundUsage, int roundPromptChars)
    {
        var roundCached = roundUsage.PromptTokensDetails?.CachedTokens ?? 0;
        var roundPrompt = roundUsage.PromptTokens ?? 0;
        var roundCompletion = roundUsage.CompletionTokens ?? 0;
        var roundTotal = roundUsage.TotalTokens ?? (roundPrompt + roundCompletion);

        // Only a round that reported prompt tokens updates the pair, so the two fields
        // describe the same round. A 0 char count (request unavailable) means no pair.
        var lastTokens = roundPrompt > 0 ? roundPrompt : accumulated?.LastRoundPromptTokens;
        int? lastChars = roundPrompt > 0
            ? (roundPromptChars > 0 ? roundPromptChars : (int?)null)
            : accumulated?.LastRoundPromptChars;

        if (accumulated == null)
        {
            return new UsageResponse
            {
                PromptTokens = roundPrompt,
                CompletionTokens = roundCompletion,
                CachedPromptTokens = roundCached,
                TotalTokens = roundTotal,
                LastRoundPromptTokens = lastTokens,
                LastRoundPromptChars = lastChars
            };
        }

        return new UsageResponse
        {
            PromptTokens = (accumulated.PromptTokens ?? 0) + roundPrompt,
            CompletionTokens = (accumulated.CompletionTokens ?? 0) + roundCompletion,
            CachedPromptTokens = (accumulated.CachedPromptTokens ?? 0) + roundCached,
            TotalTokens = (accumulated.TotalTokens ?? 0) + roundTotal,
            LastRoundPromptTokens = lastTokens,
            LastRoundPromptChars = lastChars
        };
    }
}
