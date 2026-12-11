using System.Text.Json.Nodes;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling.AssistantDefinitions;

namespace AntRunner.Chat;

/// <summary>
/// Seeds the message list for a run: system prompts, knowledge hint, context options,
/// previous (attachment) messages, and the user turn.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class ChatRunRequestSeeder
{
    /// <summary>
    /// Decides whether the run appends a user message carrying <c>options.Instructions</c>.
    /// An attachment-only turn arrives with empty Instructions: the attachment content already travels
    /// as its own user message inside <c>previous</c>. Appending ChatMessage(User, "") would put an empty
    /// content part on the wire for every provider, so the user turn is appended only when it carries
    /// text - or when nothing else in the list would speak for the user.
    /// </summary>
    internal static bool ShouldAppendUserMessage(string instructions, IReadOnlyList<ChatMessage> messages) =>
        !string.IsNullOrEmpty(instructions)
        || !messages.Any(m => m.Role == ChatRole.User);

    internal static List<ChatMessage> SeedMessages(
        RunInputs inputs,
        List<ChatMessage>? previous,
        bool isAgentInvocation,
        string? contextMessage,
        MessageAddedEventHandler? tracedMessageAdded)
    {
        var options = inputs.Options;
        var assistantDef = inputs.AssistantDef;
        var messages = new List<ChatMessage>();

        var hasKnowledge = assistantDef.Tools?.FirstOrDefault(t => t.Type == "file_search") != null;

        if (isAgentInvocation)
        {
            // Agent invocation: System instruction(s) → optional knowledge hint → Context Options → previous (attachments) → User

            if (!string.IsNullOrEmpty(assistantDef.Instructions))
            {
                messages.Add(new ChatMessage(ChatRole.System, assistantDef.Instructions));
            }

            if (hasKnowledge)
            {
                messages.Add(new ChatMessage(ChatRole.System, "Use SearchAssistantFiles for extended instructions and guidance on performing tasks"));
            }

            // Context options come AFTER primary system prompts to improve LLM attention
            if (!string.IsNullOrEmpty(contextMessage))
            {
                messages.Add(new ChatMessage(ChatRole.System, contextMessage));
            }

            if (messages.Count > 0)
            {
                tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
            }

            if (previous != null && previous.Count > 0)
            {
                foreach (var previousMessage in previous)
                {
                    messages.Add(previousMessage);
                }
            }

            if (ShouldAppendUserMessage(options.Instructions, messages))
            {
                messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
                tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
            }
        }
        else if (previous != null && previous.Count > 0)
        {
            foreach (var previousMessage in previous)
            {
                messages.Add(previousMessage);
            }
            if (!inputs.ResumeWithoutNewUserMessage && ShouldAppendUserMessage(options.Instructions, messages))
            {
                messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
                tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
            }
        }
        else
        {
            messages =
            [
                new ChatMessage(ChatRole.System, !string.IsNullOrEmpty(assistantDef.Instructions) ? assistantDef.Instructions : "You are a helpful assistant"),
            ];
            if (hasKnowledge)
            {
                messages.Add(new ChatMessage(ChatRole.System, "Use SearchAssistantFiles for extended instructions and reference guidance"));
            }
            if (ShouldAppendUserMessage(options.Instructions, messages))
            {
                messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
            }

            tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.First().Role.ToString(), messages.First().GetText()));
            tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
        }

        return messages;
    }

    internal static bool AssistantHasFilesContextOption(AssistantDefinition def)
    {
        if (def.ContextOptions == null) return false;
        return def.ContextOptions.Any(kv => kv.Value != null && kv.Value.Contains("[@files]", StringComparison.OrdinalIgnoreCase));
    }
}
