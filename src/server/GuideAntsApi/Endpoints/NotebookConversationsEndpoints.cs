using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Models.Conversations;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.DataModel;
using GuideAntsApi.Utils;
using GuideAntsApi.Services.SystemGuide;
using GuideAntsApi.Services.Conversations.Commands;
using System.Text.RegularExpressions;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Endpoints;

public static class NotebookConversationsEndpoints
{
    internal static async Task<IResult> GetConversationAsync(
        IConversationService svc,
        IConversationContextStatusService contextStatus,
        ILogger logger,
        Guid convoId,
        CancellationToken ct)
    {
        var conversation = await svc.GetConversationWithMessagesAsync(convoId);
        if (conversation == null)
        {
            return Results.NotFound();
        }

        try
        {
            var status = await contextStatus.GetAsync(convoId, ct);
            return Results.Ok(conversation with { ContextStatus = status });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The meter is advisory. Never fail a conversation load because of it.
            logger.LogWarning(ex, "Failed to compute context status for conversation {ConversationId}", convoId);
            return Results.Ok(conversation);
        }
    }

    internal static async Task<IResult> CompactConversationAsync(
        ICompactionService compactionService,
        ILogger logger,
        Guid convoId,
        CancellationToken ct)
    {
        try
        {
            var outcome = await compactionService.CompactConversationAsync(convoId, ct);
            return Results.Ok(new CompactionResultDto(
                outcome.BoundaryTurnIndex,
                outcome.MessagesSummarized,
                outcome.EstimatedTokensBefore,
                outcome.EstimatedTokensAfter));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound(new { error = "Conversation not found" });
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("Conversation is locked by", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Conflict(new { error = ex.Message });
        }
    }

    public static void MapNotebookConversationsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/projects/{projectId:guid}/notebooks/{notebookId:guid}/conversations")
            .WithTags("NotebookConversations")
            .RequireAuthorization("RequireApprovedUser")
            .WithSystemProjectAccessGuard();

        // List
        group.MapGet("/", async ([FromServices] IConversationService svc, Guid projectId, Guid notebookId, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureReaderAsync(teamAccessService, currentUserService, projectId);
            var list = await svc.GetListAsync(notebookId);
            return Results.Ok(list);
        })
        .Produces<IReadOnlyList<NotebookConversationListDto>>(StatusCodes.Status200OK);

        // Get single conversation with messages
        group.MapGet("/{convoId:guid}", async (
            [FromServices] IConversationService svc,
            [FromServices] IConversationContextStatusService contextStatus,
            [FromServices] ILoggerFactory loggerFactory,
            Guid projectId,
            Guid convoId,
            CancellationToken ct,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureReaderAsync(teamAccessService, currentUserService, projectId);
            return await GetConversationAsync(svc, contextStatus, loggerFactory.CreateLogger("NotebookConversations"), convoId, ct);
        })
        .Produces<NotebookConversationWithMessagesDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        // Create
        group.MapPost("/", async ([FromServices] IConversationService svc, Guid projectId, Guid notebookId, [FromBody] CreateConversationRequest req, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                var dto = await svc.CreateConversationAsync(notebookId, req.Title, req.SourceConversationId, req.ForkBeforeMessageId);
                return Results.Ok(dto);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new { error = "Source conversation or fork point not found" });
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces<NotebookConversationListDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status402PaymentRequired);

        // Rename
        group.MapPut("/{convoId:guid}", async ([FromServices] IConversationService svc, Guid projectId, Guid convoId, [FromBody] RenameConversationRequest req, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            await svc.RenameConversationAsync(convoId, req.Title);
            return Results.NoContent();
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent);

        // Generate and set conversation title using Conversation Title Generator assistant
        group.MapPost("/{convoId:guid}/title/generate", async (
            [FromServices] IServiceScopeFactory scopeFactory,
            Guid projectId,
            Guid convoId,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var generation = await ConversationTitleGenerator.GenerateAndApplyAsync(db, convoId);
            if (!generation.Found)
            {
                return Results.NotFound();
            }

            return Results.Ok(new { title = generation.Title });
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .WithSummary("Generate and set a conversation title using the Conversation Title Generator assistant");

        // Delete
        group.MapDelete("/{convoId:guid}", async ([FromServices] IConversationService svc, Guid projectId, Guid convoId, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            await svc.DeleteConversationAsync(convoId);
            return Results.NoContent();
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent);

        // POST compact this conversation (summarize older turns to reclaim context)
        group.MapPost("/{convoId:guid}/compact", async (
                [FromServices] ICompactionService compactionService,
                [FromServices] ILoggerFactory loggerFactory,
                Guid projectId,
                Guid notebookId,
                Guid convoId,
                CancellationToken ct,
                ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
            {
                await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
                return await CompactConversationAsync(compactionService, loggerFactory.CreateLogger("NotebookConversations"), convoId, ct);
            })
            .RequireAuthorization("RequireContributor")
            .Produces<CompactionResultDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        // POST cancel an in-flight stream turn (idempotent Stop control)
        group.MapPost("/{convoId:guid}/turns/{turnId:guid}/cancel", async (
            [FromServices] IConversationService svc,
            [FromServices] ILoggerFactory loggerFactory,
            Guid projectId,
            Guid convoId,
            Guid turnId,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                var cancelled = await svc.CancelTurnStreamAsync(convoId, turnId);
                return cancelled ? Results.NoContent() : Results.NotFound();
            }
            catch (ConversationStopInProgressException ex)
            {
                return Results.Conflict(new
                {
                    code = "STOP_IN_PROGRESS",
                    error = ex.Message,
                    turnId = ex.TurnId
                });
            }
            catch (Exception ex)
            {
                loggerFactory
                    .CreateLogger("NotebookConversationsEndpoints")
                    .LogError(
                        ex,
                        "Stop request could not confirm lifecycle completion for conversation {ConversationId} turn {TurnId}",
                        convoId,
                        turnId);
                return Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Stop not confirmed",
                    detail: "The conversation stop could not be confirmed. Keep the conversation locked and retry.");
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        // GET observer SSE (subscribe-only; does not start a turn or acquire a lock)
        group.MapGet("/{convoId:guid}/events", async (
            HttpContext ctx,
            [FromServices] IConversationService service,
            Guid projectId,
            Guid convoId,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var accept = ctx.Request.Headers.Accept.ToString();
            if (!accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Accept header must include text/event-stream" });
            }

            var existing = await service.GetConversationByIdAsync(convoId);
            if (existing == null)
            {
                return Results.NotFound(new { error = "Conversation not found" });
            }

            try
            {
                await ctx.Response.WriteSseStreamWithKeepAliveAsync(
                    service.ObserveConversationEventsAsync(convoId, ctx.RequestAborted),
                    ctx.RequestAborted);
            }
            catch (KeyNotFoundException)
            {
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    await ctx.Response.WriteAsJsonAsync(new { error = "Conversation not found" });
                }
            }

            return Results.Empty;
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        // POST send message (requires SSE via Accept: text/event-stream)
        group.MapPost("/{convoId:guid}/messages", async (
            HttpContext ctx, 
            [FromServices] IConversationService service, 
            [FromServices] GuideAntsApi.Services.LlamaCpp.INotebookModelRuntimeService runtimeService,
            [FromServices] ApplicationDbContext dbContext,
            Guid projectId,
            Guid notebookId, 
            Guid convoId, 
            [FromBody] SendMessageRequest request,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var accept = ctx.Request.Headers["Accept"].ToString();

            if (!accept.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "This endpoint requires 'Accept: text/event-stream' header for streaming responses." });
            }

            // Determine target assistant ID if name is provided
            Guid? targetAssistantId = null;
            if (!string.IsNullOrEmpty(request.AssistantName))
            {
                var preflightTeamId = await dbContext.Projects
                    .AsNoTracking()
                    .Where(p => p.Id == projectId)
                    .Select(p => (Guid?)p.TeamId)
                    .FirstOrDefaultAsync(CancellationToken.None);
                targetAssistantId = await GuideAntsApi.Services.Conversations.AssistantResolution
                    .ResolveActiveAssistantIdAsync(dbContext, request.AssistantName, preflightTeamId, CancellationToken.None);
            }

            // Preflight local runtime readiness. This endpoint must NOT start or wait on a
            // model load: loading is owned by the LlamaRuntimeModal (via /llama-runtime/load).
            // A not-ready state is reported as a 409 with the live runtimeStatus so the client
            // can restore the draft and surface the dialog (e.g. after an AI container restart
            // where no dialog is currently showing).
            // Include the per-conversation model override (client-local, sent as
            // ModelDeploymentId) in the preflight's required set. Without this the
            // preflight checks only the notebook/assistant-derived models and can
            // report "ready" while the dispatch resolves the override and hits a
            // 400 "model is not loaded" from the llama runtime.
            var runtimeStatus = await runtimeService.GetRuntimeStatusAsync(
                notebookId,
                targetAssistantId,
                CancellationToken.None,
                request.ModelDeploymentId);
            if (runtimeStatus.State != "ready"
                && (runtimeStatus.RequiredModels.Any(m => m.RuntimeConfig != null)
                    || string.Equals(runtimeStatus.State, "invalid", StringComparison.OrdinalIgnoreCase)))
            {
                return Results.Conflict(new
                {
                    error = "Local models are not ready.",
                    runtimeStatus
                });
            }

            try
            {
                await ctx.Response.WriteSseStreamWithKeepAliveAsync(
                    service.SendMessageStreamToConversationAsync(convoId, request, ctx.RequestAborted, targetAssistantId),
                    ctx.RequestAborted);
            }
            catch (UnauthorizedAccessException)
            {
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { error = "User does not have access to this project" });
                }
            }
            catch (KeyNotFoundException)
            {
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    await ctx.Response.WriteAsJsonAsync(new { error = "Conversation not found" });
                }
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Conversation is locked by", StringComparison.OrdinalIgnoreCase))
            {
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status409Conflict;
                    await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
                }
            }
            catch (ToolOAuthReconnectRequiredException ex)
            {
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status409Conflict;
                    await ctx.Response.WriteAsJsonAsync(new
                    {
                        code = "OAUTH_RECONNECT_REQUIRED",
                        message = "Reconnect required for one or more OAuth providers.",
                        providers = ex.ProviderIds
                    });
                }
            }

            return Results.Empty;
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status402PaymentRequired);

        // PATCH edit message
        group.MapPatch("/{convoId:guid}/messages/{messageId:guid}", async ([FromServices] IConversationService service, Guid projectId, Guid convoId, Guid messageId, [FromBody] EditMessageRequest request, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                await service.EditMessageAsync(messageId, request.Content);
                return Results.NoContent();
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status402PaymentRequired)
        .Produces(StatusCodes.Status404NotFound);

        // DELETE undo last
        group.MapDelete("/{convoId:guid}/messages/last", async ([FromServices] IConversationService service, Guid projectId, Guid notebookId, Guid convoId, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                await service.UndoLastForConversationAsync(convoId);
                return Results.NoContent();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new { error = "Conversation not found" });
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("Conversation is locked by", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("still streaming", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = ex.Message });
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status402PaymentRequired);

        // DELETE undo specific
        group.MapDelete("/{convoId:guid}/messages/{messageId:guid}", async ([FromServices] IConversationService service, Guid projectId, Guid notebookId, Guid convoId, Guid messageId, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                await service.UndoForConversationAsync(convoId, messageId);
                return Results.NoContent();
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("Conversation is locked by", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("still streaming", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = ex.Message });
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status402PaymentRequired);

        // POST save conversation as markdown file
        group.MapPost("/{convoId:guid}/save-as", async (
            Guid projectId,
            Guid notebookId,
            Guid convoId,
            [FromServices] IConversationService conversationService,
            [FromServices] INotebookFileService notebookFileService,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                // Get conversation with messages
                var conversation = await conversationService.GetConversationWithMessagesAsync(convoId);
                if (conversation == null)
                {
                    return Results.NotFound(new { message = "Conversation not found." });
                }

                // Convert to markdown
                var markdownContent = ConvertConversationToMarkdown(conversation);
                
                // Convert any absolute API URLs to relative paths (safety check - services should have already done this)
                markdownContent = MarkdownUrlConverter.ConvertAbsoluteToRelative(markdownContent);
                
                // Adjust paths to be relative to conversations/ folder where markdown file is saved
                markdownContent = AdjustPathsForMarkdownLocation(markdownContent);

                // Generate safe filename from conversation title
                var safeFileName = SanitizeFileName(conversation.Title);
                var fileName = $"{safeFileName}.md";
                var relativePath = $"conversations/{fileName}";

                // Save file using NotebookFileService
                var fileDto = await notebookFileService.CreateTextFileAsync(
                    projectId,
                    notebookId,
                    relativePath,
                    markdownContent
                );

                return Results.Created(
                    $"/api/projects/{projectId}/notebooks/{notebookId}/files/content?path={Uri.EscapeDataString(fileDto.RelativePath)}",
                    fileDto
                );
            }
            catch (UnauthorizedAccessException)
            {
                return Results.Unauthorized();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(
                    detail: ex.Message,
                    statusCode: 500
                );
            }
        })
        .WithName("SaveConversationAsMarkdown")
        .RequireAuthorization("RequireContributor")
        .Produces<NotebookFileDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// Creates a conversation. When <see cref="SourceConversationId"/> is set, the new
    /// conversation is a full copy of that conversation (messages + turn rows cloned).
    /// </summary>
    /// When <see cref="ForkBeforeMessageId"/> is set (requires
    /// <see cref="SourceConversationId"/>), the copy is truncated at the message's turn:
    /// only turns strictly before the fork-point message are cloned (same cut point as the
    /// Prune delete path).
    public record CreateConversationRequest(string Title, Guid? SourceConversationId = null, Guid? ForkBeforeMessageId = null);
    public record RenameConversationRequest(string Title);
    public record EditMessageRequest(string Content);


    private static string ConvertConversationToMarkdown(NotebookConversationWithMessagesDto conversation)
    {
        var sb = new System.Text.StringBuilder();
        
        // Header
        sb.AppendLine($"# {conversation.Title}");
        sb.AppendLine();
        sb.AppendLine($"**Created:** {conversation.Created:yyyy-MM-dd HH:mm:ss UTC}");
        if (conversation.LastActivity.HasValue)
        {
            sb.AppendLine($"**Last Activity:** {conversation.LastActivity.Value:yyyy-MM-dd HH:mm:ss UTC}");
        }
        if (!string.IsNullOrEmpty(conversation.AssistantName))
        {
            sb.AppendLine($"**Assistant:** {conversation.AssistantName}");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();

        // Messages (already filtered by GetConversationWithMessagesAsync to remove duplicates)
        foreach (var message in conversation.Messages)
        {
            var roleLabel = message.Role switch
            {
                ChatRole.User => "**User**",
                ChatRole.Assistant => $"**Assistant**{(string.IsNullOrEmpty(message.AssistantName) ? "" : $" ({message.AssistantName})")}",
                ChatRole.System => "**System**",
                ChatRole.Tool => "**Tool**",
                _ => $"**{message.Role}**"
            };

            sb.AppendLine(roleLabel);
            sb.AppendLine();
            sb.AppendLine(message.Content);
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "conversation";
        }

        // Remove invalid characters
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = string.Join("_", fileName.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries));
        
        // Remove leading/trailing spaces and dots
        sanitized = sanitized.Trim().TrimEnd('.');
        
        // Limit length
        if (sanitized.Length > 100)
        {
            sanitized = sanitized.Substring(0, 100);
        }

        // Ensure not empty
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            sanitized = "conversation";
        }

        return sanitized;
    }

    /// <summary>
    /// Adjusts relative paths in markdown content to be relative to the conversations/ folder.
    /// Paths like ./Output/chart.png become ../Output/chart.png when markdown is in conversations/ folder.
    /// </summary>
    private static string AdjustPathsForMarkdownLocation(string markdownContent)
    {
        if (string.IsNullOrEmpty(markdownContent))
            return markdownContent;

        // Pattern to match markdown links/images: ![alt](path) or [text](path)
        var mdPattern = new Regex(@"(!?\[[^\]]*\]\()(\.?\.?/?)([^)]+)(\))", RegexOptions.Compiled);
        
        // Pattern to match HTML src/href attributes: src="path" or href="path"
        var htmlPattern = new Regex(@"((?:src|href)\s*=\s*['""])(\.?\.?/?)([^'""]+)(['""])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        var result = markdownContent;

        // Adjust markdown links/images
        result = mdPattern.Replace(result, match =>
        {
            var linkPart = match.Groups[1].Value;  // ![alt]( or [text](
            var prefix = match.Groups[2].Value;     // ./ or ../ or empty
            var path = match.Groups[3].Value;       // The actual path
            var closing = match.Groups[4].Value;    // )

            // Skip if it's an absolute URL, external link, or special protocol
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("#", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            // Remove ./ or ../ prefix if present
            var cleanPath = path;
            if (prefix.StartsWith("./", StringComparison.Ordinal))
            {
                cleanPath = path;
            }
            else if (prefix.StartsWith("../", StringComparison.Ordinal))
            {
                cleanPath = path;
            }
            else if (prefix == ".")
            {
                cleanPath = path;
            }

            // Prepend ../ to make path relative to conversations/ folder
            var adjustedPath = cleanPath.StartsWith("../") ? cleanPath : $"../{cleanPath}";

            return $"{linkPart}{adjustedPath}{closing}";
        });

        // Adjust HTML src/href attributes
        result = htmlPattern.Replace(result, match =>
        {
            var attrPart = match.Groups[1].Value;   // src=" or href="
            var prefix = match.Groups[2].Value;     // ./ or ../ or empty
            var path = match.Groups[3].Value;       // The actual path
            var quote = match.Groups[4].Value;      // " or '

            // Skip if it's an absolute URL or special protocol
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            // Remove ./ or ../ prefix if present
            var cleanPath = path;
            if (prefix.StartsWith("./", StringComparison.Ordinal))
            {
                cleanPath = path;
            }
            else if (prefix.StartsWith("../", StringComparison.Ordinal))
            {
                cleanPath = path;
            }

            // Prepend ../ to make path relative to conversations/ folder
            var adjustedPath = cleanPath.StartsWith("../") ? cleanPath : $"../{cleanPath}";

            return $"{attrPart}{adjustedPath}{quote}";
        });

        return result;
    }
} 

