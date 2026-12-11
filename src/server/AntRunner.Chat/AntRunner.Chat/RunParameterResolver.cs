using System.Text.Json;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling.AssistantDefinitions.Storage;

namespace AntRunner.Chat;

/// <summary>
/// Deterministic parameter resolution for a run: execution-policy bag, string params,
/// sampling parameters, and the reasoning-effort lookup.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class RunParameterResolver
{
    internal static IReadOnlyDictionary<string, JsonElement> ResolveExecutionParameters(
        ResolvedExecutionPolicy policy)
    {
        return policy.Parameters;
    }

    internal static string? TryGetStringParameter(IReadOnlyDictionary<string, JsonElement> parameters, string key)
    {
        if (!parameters.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }

        return null;
    }

    internal static IReadOnlyDictionary<string, double>? BuildSamplingParameters(IReadOnlyDictionary<string, JsonElement> parameters)
    {
        Dictionary<string, double>? sampling = null;
        foreach (var (key, value) in parameters)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
            {
                continue;
            }

            sampling ??= new Dictionary<string, double>(StringComparer.Ordinal);
            sampling[key] = number;
        }

        return sampling;
    }

    internal static async Task<string?> ResolveReasoningEffortAsync(
        string? modelId,
        string? reasoningEffort,
        CancellationToken token)
    {
        return await DatabaseStorage.ResolveModelReasoningEffortAsync(modelId, reasoningEffort, token);
    }
}
