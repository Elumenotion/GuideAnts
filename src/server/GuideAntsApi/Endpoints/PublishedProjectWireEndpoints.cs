using GuideAntsApi.Endpoints.PublishedWire;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Project-level published wire API: models are the names of guides configured
/// for the project. Auth is the project API key (required). No per-route flags:
/// the endpoint surface is the configured model set.
/// </summary>
public static class PublishedProjectWireEndpoints
{
    public static void MapPublishedProjectWireEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/published/project/{projectId:guid}/v1")
            .WithTags("PublishedProjectWire")
            .AllowAnonymous()
            .RequireCors("PublicApiCors");

        group.MapGet("/models", ProjectWireModelsHandler.GetModelsAsync);
        group.MapPost("/chat/completions", ProjectWireChatHandler.PostChatCompletionsAsync);
        group.MapPost("/responses", ProjectWireChatHandler.PostResponsesAsync);
    }
}
