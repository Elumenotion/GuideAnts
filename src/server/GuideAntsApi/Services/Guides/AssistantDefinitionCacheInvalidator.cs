using AntRunner.Chat;

namespace GuideAntsApi.Services.Guides;

internal static class AssistantDefinitionCacheInvalidator
{
    public static void Invalidate(string assistantName, Guid? teamId = null)
    {
        // ClearCache and ClearRequestBuilderCache each clear both definition variants
        // (top-level and invocation), satisfying NFR-2's together-invalidation rule.
        // Only the mutated row's scope key is cleared: team rows are independent
        // copies, so a global mutation clears the global key only.
        AssistantUtility.ClearCache(assistantName, teamId);
        ThreadRun.ClearRequestBuilderCache(assistantName, teamId);
    }
}
