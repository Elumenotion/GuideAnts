using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AntRunner.Chat.Abstractions;
using GuideAnts.Logging;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Emits the full provider-bound chat request (messages, tools, sampling) when
/// Telemetry raises <c>AntRunner.Chat</c> to Debug/Trace (Chat providers → Investigating/Verbose).
/// The message text is asserted verbatim in ThreadRunTests and must keep the ThreadRun prefix.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class OutboundRequestLogger
{
    private static readonly JsonSerializerOptions OutboundRequestLogJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    internal static void LogOutboundChatRequest(int roundIndex, ChatCompletionRequest chatRequest)
    {
        if (!Logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        Logger.LogDebug(
            "ThreadRun outbound chat request. Round={RoundIndex}. Request={RequestJson}",
            roundIndex,
            LogValueSanitizer.Sanitize(BuildOutboundChatRequestLogPayload(chatRequest)));
    }

    internal static string BuildOutboundChatRequestLogPayload(ChatCompletionRequest chatRequest)
    {
        ArgumentNullException.ThrowIfNull(chatRequest);

        var root = JsonSerializer.SerializeToNode(chatRequest, OutboundRequestLogJsonOptions) as JsonObject
            ?? new JsonObject();

        if (chatRequest.SamplingParameters is { Count: > 0 })
        {
            var sampling = new JsonObject();
            foreach (var (key, value) in chatRequest.SamplingParameters)
            {
                sampling[key] = value;
            }

            root["sampling_parameters"] = sampling;
        }

        return root.ToJsonString(OutboundRequestLogJsonOptions);
    }
}
