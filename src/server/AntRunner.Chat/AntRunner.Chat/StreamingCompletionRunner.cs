using System.Net.Sockets;
using System.Text;
using AntRunner.Chat.Abstractions;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Issues a completion to a chat provider: streaming with retry/recovery, non-streaming,
/// and the context-overflow classification chokepoint.
/// Declared shape (review finding 7): all members stay static with the api passed per call,
/// exactly as in the pre-refactor ThreadRun. Overflow classification keeps the D5 contract:
/// propagate, never unwind, never retry.
/// Extracted from ThreadRun (refactor plan v2, step 3).
/// </summary>
internal static class StreamingCompletionRunner
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    private const int StreamRetryMaxAttempts = 2;
    private static readonly TimeSpan[] StreamRetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10)
    ];

    /// <summary>
    /// Single provider-agnostic chokepoint for issuing a completion. Normalizes any provider's
    /// "context window exceeded" failure into <see cref="ChatContextOverflowException"/> so every
    /// provider surfaces the same typed exception, regardless of which chat provider is in use.
    /// Raw-HTTP clients that strip their body (e.g. llama-server) already throw the typed
    /// exception; SDK-based clients (OpenAI, Anthropic) surface the marker text in their thrown
    /// exception and are translated here. The caller lets it propagate uncaught (D5) -- no
    /// unwind, no retry.
    /// </summary>
    internal static async Task<ChatCompletionResponse> InvokeCompletionAsync(
        IChatCompletionClient api,
        ChatCompletionRequest chatRequest,
        StreamingMessageProgressEventHandler? onStream,
        CancellationToken token)
    {
        try
        {
            return onStream != null
                ? await GetCompletionAndStreamAsync(api, chatRequest, onStream, token)
                : await api.GetCompletionAsync(chatRequest, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ChatContextOverflowException)
        {
            // Already classified at the source (e.g. llama client) — let it propagate (D5).
            throw;
        }
        catch (Exception ex) when (ChatContextOverflowClassifier.Matches(ex))
        {
            throw new ChatContextOverflowException(
                "The request exceeded the model's context window.",
                upstreamDetail: ChatContextOverflowClassifier.Excerpt(ex),
                innerException: ex);
        }
    }

    internal static TimeSpan GetStreamRetryDelay(int attempt)
    {
        var index = Math.Clamp(attempt - 1, 0, StreamRetryDelays.Length - 1);
        return StreamRetryDelays[index];
    }

    internal static bool IsTransientStreamFailure(Exception ex, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (ex is OperationCanceledException)
        {
            return false;
        }

        if (ex is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode == null)
            {
                return true;
            }

            var statusCode = (int)httpEx.StatusCode.Value;
            return statusCode >= 500 || statusCode == 408 || statusCode == 429;
        }

        if (ex is IOException || ex is SocketException)
        {
            return true;
        }

        return ex.InnerException != null && IsTransientStreamFailure(ex.InnerException, cancellationToken);
    }

    private static async Task<ChatCompletionResponse> GetCompletionAndStreamAsync(
        IChatCompletionClient api,
        ChatCompletionRequest chatRequest,
        StreamingMessageProgressEventHandler streamingMessageProgress,
        CancellationToken cancellationToken)
    {
        if (streamingMessageProgress == null)
        {
            // should not happen but guard anyway
            return await api.GetCompletionAsync(chatRequest, cancellationToken);
        }

        var streamedContent = new StringBuilder();
        var streamedThinking = new StringBuilder();
        var hasStreamed = false;
        Exception? lastException = null;
        var attempt = 0;

        while (true)
        {
            try
            {
                // Streaming handler returns deltas on the same thread
                var finalResponse = await api.StreamCompletionAsync(chatRequest, partialResponse =>
                {
                    var delta = partialResponse.FirstChoice?.Delta;
                    if (!string.IsNullOrEmpty(delta?.Content))
                    {
                        var finishReason = partialResponse.FirstChoice?.FinishReason;
                        var isThinking = string.Equals(finishReason, "thinking", StringComparison.OrdinalIgnoreCase);
                        var roleName = isThinking
                            ? "assistant_thinking"
                            : delta?.Role?.ToString() ?? ChatRole.Assistant.ToString();
                        var normalized = ChatRunResultFactory.NormalizeAssistantText(delta!.Content);
                        if (!string.IsNullOrEmpty(normalized))
                        {
                            if (isThinking)
                            {
                                streamedThinking.Append(normalized);
                            }
                            else
                            {
                                streamedContent.Append(normalized);
                            }
                            hasStreamed = true;
                        }
                        streamingMessageProgress.Invoke(null, new StreamingMessageProgressEventArgs(roleName, normalized));
                    }
                }, cancellationToken);

                return finalResponse;
            }
            catch (ChatStreamCancelledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IChatPartialCompletionException partialEx)
            {
                if (partialEx.PartialResponse == null && hasStreamed)
                {
                    throw new ChatPartialCompletionException(
                        partialEx.TerminationStatus,
                        BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                        ex);
                }

                throw;
            }
            catch (OperationCanceledException) when (hasStreamed)
            {
                throw new ChatStreamCancelledException(
                    BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsTransientStreamFailure(ex, cancellationToken))
            {
                lastException = ex;

                if (hasStreamed)
                {
                    var recovered = await TryRecoverStreamAsync(
                        api,
                        chatRequest,
                        streamedContent.ToString(),
                        streamingMessageProgress,
                        cancellationToken);
                    if (recovered != null)
                    {
                        return recovered;
                    }

                    break;
                }

                attempt++;
                if (attempt >= StreamRetryMaxAttempts)
                {
                    break;
                }

                var delay = GetStreamRetryDelay(attempt);
                Logger.LogWarning(
                    "Streaming attempt {Attempt} failed with {ExceptionType}. Retrying in {DelayMs}ms.",
                    attempt,
                    ex.GetType().Name,
                    delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken);
            }
        }

        if (lastException != null && hasStreamed)
        {
            if (lastException is IChatPartialCompletionException partialEx && partialEx.PartialResponse == null)
            {
                throw new ChatPartialCompletionException(
                    partialEx.TerminationStatus,
                    BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                    lastException);
            }

            if (lastException is ChatStreamCancelledException)
            {
                throw new ChatStreamCancelledException(
                    BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                    cancellationToken);
            }
        }

        throw lastException ?? new InvalidOperationException("Streaming failed without exception.");
    }

    private static async Task<ChatCompletionResponse?> TryRecoverStreamAsync(
        IChatCompletionClient api,
        ChatCompletionRequest chatRequest,
        string streamedContent,
        StreamingMessageProgressEventHandler streamingMessageProgress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(streamedContent))
        {
            return null;
        }

        ChatCompletionResponse response;
        try
        {
            response = await api.GetCompletionAsync(chatRequest, cancellationToken);
        }
        catch (Exception ex) when (IsTransientStreamFailure(ex, cancellationToken))
        {
            Logger.LogWarning("Streaming recovery failed with {ExceptionType}.", ex.GetType().Name);
            return null;
        }

        var fullText = ChatRunResultFactory.NormalizeAssistantText(response.FirstChoice?.Message?.GetText());
        if (!fullText.StartsWith(streamedContent, StringComparison.Ordinal))
        {
            Logger.LogWarning("Streaming recovery response did not match streamed prefix; aborting recovery.");
            return null;
        }

        var remaining = fullText[streamedContent.Length..];
        if (!string.IsNullOrEmpty(remaining))
        {
            streamingMessageProgress.Invoke(
                null,
                new StreamingMessageProgressEventArgs(ChatRole.Assistant.ToString(), remaining));
        }

        return response;
    }

    private static ChatCompletionResponse BuildPartialStreamResponse(string assistantText, string thinkingText)
    {
        IReadOnlyList<ChatThinkingBlock>? thinkingBlocks = string.IsNullOrWhiteSpace(thinkingText)
            ? null
            : [ChatThinkingBlock.ForThinking(thinkingText, string.Empty)];

        IReadOnlyList<ChatContent> content = string.IsNullOrWhiteSpace(assistantText)
            ? []
            : [new ChatContent(assistantText)];

        var message = new ChatMessage(ChatRole.Assistant, content, toolCalls: null, thinkingBlocks);
        return new ChatCompletionResponse(
            [new ChatChoice(message, "cancelled")],
            usage: null);
    }
}
