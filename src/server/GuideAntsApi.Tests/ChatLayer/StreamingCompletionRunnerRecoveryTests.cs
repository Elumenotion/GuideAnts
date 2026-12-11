using AntRunner.Chat;
using AntRunner.Chat.Abstractions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Refactor plan v2, 6.2(6): the stream recovery path, reachable only through
/// InvokeCompletionAsync's streaming machinery. After content has streamed and a transient
/// failure hits, recovery (a non-streaming GetCompletionAsync) is attempted once: a response
/// that does not start with the streamed prefix aborts recovery, and a second transient
/// failure on the recovery call must not throw from the recovery helper itself.
/// </summary>
[TestClass]
public sealed class StreamingCompletionRunnerRecoveryTests
{
    [TestMethod]
    public async Task InvokeCompletionAsync_TransientAfterStreaming_UnmatchedPrefix_AbortsRecovery_AndThrowsOriginal()
    {
        var api = new StreamThenTransientClient(
            streamedContent: "Hello ",
            recoveryResponse: "Totally different answer");

        var act = async () => await StreamingCompletionRunner.InvokeCompletionAsync(
            api,
            BuildRequest(),
            (_, _) => { },
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<HttpRequestException>();
        api.GetCalls.Should().Be(1, "recovery was attempted once and aborted on the unmatched prefix");
    }

    [TestMethod]
    public async Task InvokeCompletionAsync_TransientAfterStreaming_MatchedPrefix_ResolvesWithRemainingDelta()
    {
        var api = new StreamThenTransientClient(
            streamedContent: "Hello ",
            recoveryResponse: "Hello world");

        var deltas = new List<string>();
        var response = await StreamingCompletionRunner.InvokeCompletionAsync(
            api,
            BuildRequest(),
            (_, e) => deltas.Add(e.ContentDelta),
            CancellationToken.None);

        response.FirstChoice!.Message.GetText().Should().Be("Hello world");
        deltas.Should().Contain("world", "the un-streamed remainder is emitted as one delta");
    }

    [TestMethod]
    public async Task InvokeCompletionAsync_TransientAfterStreaming_SecondTransient_DoesNotThrowFromRecovery()
    {
        // Recovery call itself fails transiently: TryRecoverStreamAsync swallows it and returns
        // null; the loop then rethrows the LAST exception, not a second-chance failure.
        var api = new StreamThenTransientClient(
            streamedContent: "Hello ",
            recoveryResponse: null);

        var act = async () => await StreamingCompletionRunner.InvokeCompletionAsync(
            api,
            BuildRequest(),
            (_, _) => { },
            CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        api.GetCalls.Should().Be(1);
    }

    private static ChatCompletionRequest BuildRequest() =>
        new(messages: [new ChatMessage(ChatRole.User, "hi")], model: "test-model");

    /// <summary>
    /// Streams one content delta, then fails transiently. The recovery (non-streaming) call
    /// returns RecoveryResponse, or throws another transient failure when it is null.
    /// </summary>
    private sealed class StreamThenTransientClient : IChatCompletionClient
    {
        private readonly string _streamedContent;
        private readonly string? _recoveryResponse;

        public StreamThenTransientClient(string streamedContent, string? recoveryResponse)
        {
            _streamedContent = streamedContent;
            _recoveryResponse = recoveryResponse;
        }

        public bool SupportsToolChoiceNone => true;
        public int GetCalls { get; private set; }

        public Task<ChatCompletionResponse> GetCompletionAsync(
            ChatCompletionRequest request, CancellationToken cancellationToken = default)
        {
            GetCalls++;
            if (_recoveryResponse is null)
            {
                throw new HttpRequestException("recovery also failed");
            }

            return Task.FromResult(Response(_recoveryResponse));
        }

        public Task<ChatCompletionResponse> StreamCompletionAsync(
            ChatCompletionRequest request,
            Action<ChatCompletionChunk> onChunk,
            CancellationToken cancellationToken = default)
        {
            onChunk(new ChatCompletionChunk(
                [new ChatChoiceDelta(new ChatDelta(ChatRole.Assistant, _streamedContent), null)]));
            throw new HttpRequestException("stream dropped");
        }

        private static ChatCompletionResponse Response(string text) =>
            new([new ChatChoice(new ChatMessage(ChatRole.Assistant, text), "stop")], usage: null);
    }
}
