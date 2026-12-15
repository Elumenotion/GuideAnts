using System.Text;
using GuideAntsApi.DataModel;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Services.PublishedWireApi;
using GuideAntsApi.Services.Routing;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints.PublishedWire;

/// <summary>
/// Chat wire handlers for the project-level published API. Same response shapes
/// as <see cref="PublishedOpenAiChatWireHandler"/>; the differences are the
/// resolver (project key + guide-model resolution), the model name (the resolved
/// guide model, not a configured alias) and the absence of PublishedGuide-based
/// alias/limit machinery.
/// </summary>
public static class ProjectWireChatHandler
{
    public static async Task<IResult> PostChatCompletionsAsync(
        HttpContext httpContext,
        [FromRoute] Guid projectId,
        [FromBody] OpenAiChatCompletionsRequest request,
        [FromServices] IProjectWireApiExecutionContextResolver resolver,
        [FromServices] IPublishedConversationService publishedConversationService,
        [FromServices] ApplicationDbContext db)
    {
        var resolution = await resolver.ResolveAsync(
            httpContext,
            projectId,
            request.Model,
            httpContext.RequestAborted);
        if (!resolution.Success)
        {
            return resolution.ErrorResult!;
        }

        var context = resolution.Context!;
        var modelName = ProjectWireApiExecutionContextResolver.EffectiveModelName(resolution.Model!);

        var clientPrompt = WireClientRequestParser.BuildOpenAiChatClientPrompt(request.Messages);
        var instructions = clientPrompt.UserPrompt;
        if (string.IsNullOrWhiteSpace(instructions))
        {
            return OpenAiWireErrorResults.Create(
                StatusCodes.Status400BadRequest,
                "At least one textual message is required.",
                type: "invalid_request_error",
                code: "invalid_messages",
                param: "messages");
        }

        try
        {
            var streamHandle = await WireConversationExecutor.StartConversationStreamAsync(
                publishedConversationService,
                context,
                instructions,
                httpContext.RequestAborted,
                clientMessages: clientPrompt.PrefixMessages);

            if (request.Stream == true)
            {
                var createdStream = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var completionId = $"chatcmpl_{Guid.NewGuid():N}";
                var streamState = new WireStreamAdapter.OpenAiChatStreamState();

                return Results.Stream(async outputStream =>
                {
                    await foreach (var sseChunk in WireStreamAdapter.WriteOpenAiChatCompletionsSseAsync(
                                       streamHandle.Events,
                                       completionId,
                                       modelName,
                                       createdStream,
                                       WireResponseSerializer.ResolvePublicApiOrigin(httpContext),
                                       streamState,
                                       httpContext.RequestAborted))
                    {
                        var bytes = Encoding.UTF8.GetBytes(sseChunk);
                        await outputStream.WriteAsync(bytes, httpContext.RequestAborted);
                        await outputStream.FlushAsync(httpContext.RequestAborted);
                    }
                }, contentType: "text/event-stream");
            }

            var conversation = await WireConversationExecutor.CollectWireConversationResultAsync(
                streamHandle.Events,
                db,
                streamHandle.ConversationId,
                httpContext.RequestAborted);

            if (!string.IsNullOrWhiteSpace(conversation.ErrorPayload))
            {
                return OpenAiWireErrorResults.ProviderNotReady("Provider execution failed for this request.");
            }

            var finishReason = conversation.PendingClientTool ? "tool_calls" : "stop";
            var assistantContent = string.IsNullOrWhiteSpace(conversation.Text)
                ? null
                : conversation.Text;

            var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var usage = WireStreamPayloadReader.BuildOpenAiUsage(conversation.PromptTokens, conversation.CompletionTokens);
            var message = new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["content"] = assistantContent
            };

            return Results.Json(new
            {
                id = $"chatcmpl_{Guid.NewGuid():N}",
                @object = "chat.completion",
                created,
                model = modelName,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message,
                        finish_reason = finishReason
                    }
                },
                usage
            }, WireJson.SerializationOptions);
        }
        catch (RoutingException ex)
        {
            return OpenAiWireErrorResults.ProviderNotReady(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return OpenAiWireErrorResults.ProviderNotReady(ex.Message);
        }
    }
}
