using GuideAntsApi.DataModel;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Services.PublishedWireApi;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints.PublishedWire;

/// <summary>
/// Thin adapter for the project-level published API. Resolves the execution
/// target (project key auth + guide-model resolution) and delegates the entire
/// chat flow to <see cref="WireChatFlowCore"/>, which is shared with
/// <see cref="PublishedOpenAiChatWireHandler"/>. The only project-specific
/// difference is the model name: the resolved guide model, not a configured
/// PublishedGuide alias.
/// </summary>
public static class ProjectWireChatHandler
{
    public static async Task<IResult> PostChatCompletionsAsync(
        HttpContext httpContext,
        [FromRoute] Guid projectId,
        [FromBody] OpenAiChatCompletionsRequest request,
        [FromServices] IProjectWireApiExecutionContextResolver resolver,
        [FromServices] IPublishedConversationService publishedConversationService,
        [FromServices] INotebookFileService notebookFileService,
        [FromServices] IHttpClientFactory httpClientFactory,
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

        return await WireChatFlowCore.PostChatCompletionsAsync(
            httpContext,
            resolution.Context!,
            ProjectWireApiExecutionContextResolver.EffectiveModelName(resolution.Model!),
            request,
            publishedConversationService,
            notebookFileService,
            httpClientFactory,
            db);
    }

    public static async Task<IResult> PostResponsesAsync(
        HttpContext httpContext,
        [FromRoute] Guid projectId,
        [FromBody] OpenAiResponsesRequest request,
        [FromServices] IProjectWireApiExecutionContextResolver resolver,
        [FromServices] IPublishedConversationService publishedConversationService,
        [FromServices] INotebookFileService notebookFileService,
        [FromServices] IHttpClientFactory httpClientFactory,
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

        return await WireChatFlowCore.PostResponsesAsync(
            httpContext,
            resolution.Context!,
            ProjectWireApiExecutionContextResolver.EffectiveModelName(resolution.Model!),
            request,
            publishedConversationService,
            notebookFileService,
            httpClientFactory,
            db);
    }
}
