using GuideAntsApi.DataModel;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Services.PublishedWireApi;
using GuideAntsApi.Services.Routing;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints.PublishedWire;

/// <summary>
/// Thin adapter for the published-guide wire API. Resolves the execution
/// target (pub key auth + configured model alias) and delegates the entire
/// chat flow to <see cref="WireChatFlowCore"/>, which is shared with
/// <see cref="ProjectWireChatHandler"/>.
/// </summary>
public static class PublishedOpenAiChatWireHandler
{
    public static async Task<IResult> PostChatCompletionsAsync(
        HttpContext httpContext,
        [FromRoute] Guid pubId,
        [FromBody] OpenAiChatCompletionsRequest request,
        [FromServices] IPublishedApiExecutionContextResolver executionContextResolver,
        [FromServices] IPublishedConversationService publishedConversationService,
        [FromServices] INotebookFileService notebookFileService,
        [FromServices] IHttpClientFactory httpClientFactory,
        [FromServices] ApplicationDbContext db)
    {
        var resolution = await executionContextResolver.ResolveAsync(
            httpContext,
            pubId,
            endpointName: "chat.completions",
            ct: httpContext.RequestAborted);
        if (!resolution.Success)
        {
            return resolution.ErrorResult!;
        }

        var context = resolution.Context!;
        var modelAlias = WireModelAliasResolver.ResolveModelAliasOrError(context, WireModelAliasResolver.AliasKeys.Guide, request.Model);
        if (modelAlias.ErrorResult != null)
        {
            return modelAlias.ErrorResult;
        }

        return await WireChatFlowCore.PostChatCompletionsAsync(
            httpContext,
            context,
            modelAlias.Alias,
            request,
            publishedConversationService,
            notebookFileService,
            httpClientFactory,
            db);
    }

    public static async Task<IResult> PostResponsesAsync(
        HttpContext httpContext,
        [FromRoute] Guid pubId,
        [FromBody] OpenAiResponsesRequest request,
        [FromServices] IPublishedApiExecutionContextResolver executionContextResolver,
        [FromServices] IPublishedConversationService publishedConversationService,
        [FromServices] INotebookFileService notebookFileService,
        [FromServices] IHttpClientFactory httpClientFactory,
        [FromServices] ApplicationDbContext db)
    {
        var resolution = await executionContextResolver.ResolveAsync(
            httpContext,
            pubId,
            endpointName: "responses",
            ct: httpContext.RequestAborted);
        if (!resolution.Success)
        {
            return resolution.ErrorResult!;
        }

        var context = resolution.Context!;
        var modelAlias = WireModelAliasResolver.ResolveModelAliasOrError(context, WireModelAliasResolver.AliasKeys.Guide, request.Model);
        if (modelAlias.ErrorResult != null)
        {
            return modelAlias.ErrorResult;
        }

        return await WireChatFlowCore.PostResponsesAsync(
            httpContext,
            context,
            modelAlias.Alias,
            request,
            publishedConversationService,
            notebookFileService,
            httpClientFactory,
            db);
    }
}
