using AntRunner.ToolCalling;
using AntRunner.Chat.Abstractions;

namespace AntRunner.Chat
{
    public class ChatConversationException : Exception
    {
        public ChatRunOutput? ChatRunOutput { get; private set; }

        public ChatConversationException(Exception ex, ChatRunOutput? chatRunOutput)
            : base(BuildMessage(ex), ex)
        {
            ChatRunOutput = chatRunOutput;
        }

        private static string BuildMessage(Exception ex)
        {
            var message = ex.Message?.Trim();
            return string.IsNullOrWhiteSpace(message)
                ? "Chat run failed."
                : message;
        }
    }

    /// <summary>
    /// Thrown when a chat run is cancelled. Always carries the work that already took place
    /// (messages, files, and any accumulated token usage) so the host can complete the turn.
    /// </summary>
    public sealed class ChatRunCancelledException : OperationCanceledException
    {
        public ChatRunOutput ChatRunOutput { get; }

        public ChatRunCancelledException(ChatRunOutput chatRunOutput)
            : base("Chat run was cancelled.")
        {
            ChatRunOutput = chatRunOutput ?? throw new ArgumentNullException(nameof(chatRunOutput));
        }
    }

    /// <summary>
    /// Responsible for running assistant threads through interaction with various utilities.
    /// </summary>
    public class ChatRunner
    {

        /// <summary>
        /// Executes a chat conversation thread with an AI assistant.
        /// </summary>
        /// <param name="chatRunOptions">Options and settings for running the chat, including assistant name and instructions.</param>
        /// <param name="clientFactory">Client factory for the configured chat provider.</param>
        /// <param name="previousMessages">Optional list of messages from a previous conversation for context continuity.</param>
        /// <param name="httpClient">Optional HttpClient instance for making HTTP requests, with a default fallback if not provided.</param>
        /// <param name="messageAdded">Optional event handler for when a message is added.</param>
        /// <param name="streamingMessageProgress">Optional event handler for streaming message progress.</param>
        /// <param name="projectId">Optional project ID for notebook context injection.</param>
        /// <param name="notebookId">Optional notebook ID for notebook context injection.</param>
        /// <returns>
        /// Returns a <see cref="ChatRunOutput"/> containing the results of the chat run, including the final state of the conversation.
        /// </returns>
        /// <exception cref="Exception">Thrown when the assistant definition cannot be found.</exception>
        /// <exception cref="ChatConversationException">Thrown when an error occurs during the chat conversation, encapsulating the current run results.</exception>
        public static async Task<ChatRunOutput?> RunThread(
            ChatRunOptions chatRunOptions,
            IChatCompletionClientFactory clientFactory,
            List<ChatMessage>? previousMessages = null,
            HttpClient? httpClient = null,
            MessageAddedEventHandler? messageAdded = null,
            StreamingMessageProgressEventHandler? streamingMessageProgress = null,
            string? projectId = null,
            string? notebookId = null,
            string? conversationId = null,
            int turnIndex = 0,
            Guid? assistantId = null,
            Guid? notebookConversationMessageId = null,
            Action<ToolActivityUpdate>? toolActivitySink = null,
            CancellationToken cancellationToken = default,
            Guid? executionId = null)
        {
            // Create InvocationContext if we have the required context parameters
            InvocationContext? ctx = null;
            if (!string.IsNullOrWhiteSpace(projectId) && !string.IsNullOrWhiteSpace(notebookId) &&
                !string.IsNullOrWhiteSpace(conversationId))
            {
                if (Guid.TryParse(projectId, out var pId) && Guid.TryParse(notebookId, out var nId) &&
                    Guid.TryParse(conversationId, out var cId))
                {
                    // Prefer the team carried on the run options (resolved from the
                    // already-loaded project graph by the entry point); fall back to
                    // a project lookup. Fail closed when neither yields a team.
                    var teamId = chatRunOptions.TeamId;
                    if (!teamId.HasValue || teamId.Value == Guid.Empty)
                    {
                        teamId = await AntRunner.ToolCalling.AssistantDefinitions.Storage.DatabaseStorage
                            .GetTeamIdFromProjectIdAsync(pId);
                    }

                    if (!teamId.HasValue || teamId.Value == Guid.Empty)
                    {
                        throw new InvalidOperationException(
                            "Project-path chat run has no team: project " + pId + " has no TeamId.");
                    }

                    ctx = new InvocationContext(
                        pId,
                        nId,
                        cId,
                        chatRunOptions.oAuthUserAccessToken,
                        chatRunOptions.ExternalAuthTokens)
                    {
                        TurnIndex = turnIndex,
                        ExecutionId = executionId,
                        AssistantId = assistantId,
                        TeamId = teamId,
                        NotebookConversationMessageId = notebookConversationMessageId,
                        ToolActivitySink = toolActivitySink
                    };
                }
            }

            // Delegate to the new execution engine
            return await ThreadRun.ExecuteAsync(
                chatRunOptions,
                clientFactory,
                previousMessages,
                httpClient,
                messageAdded,
                streamingMessageProgress,
                onExternalToolCall: null,
                resumeWithoutNewUserMessage: false,
                ctx,
                cancellationToken,
                isAgentInvocation: false);
        }
       
    }
}
