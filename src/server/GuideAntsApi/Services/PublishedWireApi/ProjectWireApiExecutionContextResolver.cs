using GuideAntsApi.DataModel;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Endpoints;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.SandboxWireApi;
using GuideAntsApi.Services.Usage;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.PublishedWireApi;

/// <summary>
/// Resolution result for a project-level wire request. Carries the standard
/// <see cref="PublishedApiExecutionContext"/> (built without a PublishedGuide -
/// the project facility has none) plus the resolved model row for the handlers.
/// </summary>
public sealed record ProjectWireApiResolution(
    bool Success,
    PublishedApiExecutionContext? Context,
    DataModel.Models.ProjectPublishedApiModel? Model,
    IResult? ErrorResult)
{
    public static ProjectWireApiResolution Pass(PublishedApiExecutionContext context, DataModel.Models.ProjectPublishedApiModel model) =>
        new(true, context, model, null);

    public static ProjectWireApiResolution Fail(IResult errorResult) =>
        new(false, null, null, errorResult);
}

/// <summary>
/// Resolves a request against the project-level published wire API:
/// config exists and is active, the caller is authenticated - either with the
/// project API key or with a sandbox wire execution JWT (same validation the
/// sandbox wire API uses) - the requested model maps to a configured guide,
/// and the guide's notebook exists - created on first invocation
/// ("{Guide.Name} for Project API") when it does not.
/// </summary>
public interface IProjectWireApiExecutionContextResolver
{
    Task<ProjectWireApiResolution> ResolveAsync(
        HttpContext httpContext,
        Guid projectId,
        string? requestedModel,
        CancellationToken ct = default);
}

public sealed class ProjectWireApiExecutionContextResolver : IProjectWireApiExecutionContextResolver
{
    public const string WireApiSourceChannel = "project_wire_api";

    private readonly ApplicationDbContext _db;
    private readonly INotebookService _notebookService;
    private readonly ISandboxWireJwtService _jwtService;
    private readonly ILogger<ProjectWireApiExecutionContextResolver> _logger;

    public ProjectWireApiExecutionContextResolver(
        ApplicationDbContext db,
        INotebookService notebookService,
        ISandboxWireJwtService jwtService,
        ILogger<ProjectWireApiExecutionContextResolver> logger)
    {
        _db = db;
        _notebookService = notebookService;
        _jwtService = jwtService;
        _logger = logger;
    }

    public async Task<ProjectWireApiResolution> ResolveAsync(
        HttpContext httpContext,
        Guid projectId,
        string? requestedModel,
        CancellationToken ct = default)
    {
        var api = await _db.ProjectPublishedApis
            .AsNoTracking()
            .Include(a => a.Models)
            .ThenInclude(m => m.Guide)
            .FirstOrDefaultAsync(a => a.ProjectId == projectId, ct);

        if (api is null || !api.Active)
        {
            return ProjectWireApiResolution.Fail(OpenAiWireErrorResults.EndpointDisabled("project"));
        }

        // Sandbox wire execution JWTs are accepted alongside the project API key:
        // the same per-run token the sandbox wire API mints and validates. The JWT
        // carries its own project binding, which must match the routed project.
        var sandboxWireGrant = TryReadSandboxWireGrant(httpContext);
        if (sandboxWireGrant is null && !ApiKeyIsValid(api, httpContext, out var apiKeyFailure))
        {
            return ProjectWireApiResolution.Fail(apiKeyFailure!);
        }

        if (sandboxWireGrant is not null && sandboxWireGrant.ProjectId != projectId)
        {
            _logger.LogWarning(
                "Sandbox wire JWT for project {TokenProjectId} presented to project {RouteProjectId} wire API.",
                sandboxWireGrant.ProjectId,
                projectId);
            return ProjectWireApiResolution.Fail(
                OpenAiWireErrorResults.AuthenticationFailed(
                    "Invalid sandbox wire token.",
                    code: "invalid_sandbox_wire_token"));
        }

        var model = ResolveModel(api, requestedModel);
        if (model is null)
        {
            return ProjectWireApiResolution.Fail(
                OpenAiWireErrorResults.Create(
                    StatusCodes.Status404NotFound,
                    string.IsNullOrWhiteSpace(requestedModel)
                        ? "No model configured for this project."
                        : $"Unknown model '{requestedModel}'.",
                    type: "invalid_request_error",
                    code: "invalid_model"));
        }

        if (!model.Enabled)
        {
            return ProjectWireApiResolution.Fail(OpenAiWireErrorResults.EndpointDisabled("model"));
        }

        var notebookId = model.NotebookId;
        if (notebookId is null)
        {
            var created = await EnsureNotebookAsync(projectId, model, ct);
            if (created is null)
            {
                return ProjectWireApiResolution.Fail(
                    OpenAiWireErrorResults.ProviderNotReady("The project's published API could not provision a notebook for this guide."));
            }

            notebookId = created;
            model.NotebookId = created;
        }

        var effectiveModelName = EffectiveModelName(model);
        var projectTeamId = await _db.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => (Guid?)p.TeamId)
            .FirstOrDefaultAsync(ct);
        var context = new PublishedApiExecutionContext(
            PubId: api.Id,
            ProjectId: projectId,
            NotebookId: notebookId.Value,
            GuideId: model.GuideId,
            PublishedGuide: null!,
            WireApiConfig: new PublishedWireApiConfigDto { Enabled = true },
            AuthMode: sandboxWireGrant is null ? PublishedApiAuthMode.ApiKey : PublishedApiAuthMode.AppIdentity,
            ExternalUserIdentity: sandboxWireGrant is null
                ? null
                : $"sandbox:{sandboxWireGrant.ExecutionId:N}",
            InternalUserId: null,
            SourceChannel: WireApiSourceChannel,
            ExternalRequestId: ResolveExternalRequestId(httpContext),
            EndpointName: string.Empty,
            TeamId: projectTeamId ?? Guid.Empty);

        // Handlers that read PublishedGuide (adapter TargetAssistantName, usage adapter) must
        // not run against a null guide; the project handlers below carry the model name instead.
        httpContext.Items[PublishedApiExecutionContextResolver.HttpContextItemKey] = context;
        UsageAttributionHttpContext.Set(
            httpContext,
            new UsageAttributionContext(
                PublishedGuideId: null,
                SourceChannel: WireApiSourceChannel,
                ExternalRequestId: context.ExternalRequestId,
                ExternalUserIdentity: context.ExternalUserIdentity));

        return ProjectWireApiResolution.Pass(context, model);
    }

    /// <summary>Model name clients use: ModelName when set, otherwise the guide's name.</summary>
    public static string EffectiveModelName(DataModel.Models.ProjectPublishedApiModel model) =>
        !string.IsNullOrWhiteSpace(model.ModelName) ? model.ModelName : (model.Guide?.Name ?? string.Empty);

    private static DataModel.Models.ProjectPublishedApiModel? ResolveModel(
        DataModel.Models.ProjectPublishedApi api,
        string? requestedModel)
    {
        if (string.IsNullOrWhiteSpace(requestedModel))
        {
            return api.Models.FirstOrDefault(m => m.Enabled);
        }

        return api.Models.FirstOrDefault(m =>
            string.Equals(EffectiveModelName(m), requestedModel, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<Guid?> EnsureNotebookAsync(
        Guid projectId,
        DataModel.Models.ProjectPublishedApiModel model,
        CancellationToken ct)
    {
        try
        {
            var guideName = model.Guide?.Name ?? "Guide";
            var dto = await _notebookService.CreateAsync(
                projectId,
                new CreateNotebookDto
                {
                    Title = $"{guideName} for Project API",
                    Description = $"Project API notebook for {guideName}",
                    GuideId = model.GuideId
                });

            // Persist on the tracked row; re-check if a concurrent request won the race.
            var tracked = await _db.ProjectPublishedApiModels
                .FirstOrDefaultAsync(m => m.Id == model.Id, ct);
            if (tracked is null)
            {
                return null;
            }

            if (tracked.NotebookId is null)
            {
                tracked.NotebookId = dto.Id;
                await _db.SaveChangesAsync(ct);
            }

            return tracked.NotebookId;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to provision project API notebook for guide {GuideId}", model.GuideId);
            return null;
        }
    }

    /// <summary>
    /// Reads a sandbox wire execution JWT from the bearer token, using the same
    /// validation as the sandbox wire API. Returns null when no bearer token is
    /// present or the token does not validate; callers fall back to the API key.
    /// </summary>
    private SandboxWireExecutionGrant? TryReadSandboxWireGrant(HttpContext httpContext)
    {
        var authorization = httpContext.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization) ||
            !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = authorization["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        if (!_jwtService.TryValidate(token, out var grant, out var failureReason))
        {
            _logger.LogWarning("Project wire API rejected sandbox wire token: {Reason}", failureReason);
            return null;
        }

        return grant;
    }

    private static bool ApiKeyIsValid(
        DataModel.Models.ProjectPublishedApi api,
        HttpContext httpContext,
        out IResult? failure)
    {
        // The API key is required: a missing hash or a missing/wrong header both fail with 401.
        if (string.IsNullOrWhiteSpace(api.ApiKeyHash))
        {
            failure = OpenAiWireErrorResults.AuthenticationFailed(
                "This project's published API requires an API key. None is configured.",
                code: "api_key_not_configured");
            return false;
        }

        var providedKey = ReadApiKey(httpContext);
        if (string.IsNullOrWhiteSpace(providedKey) ||
            !string.Equals(PublishedGuideAuthService.HashApiKey(providedKey), api.ApiKeyHash, StringComparison.OrdinalIgnoreCase))
        {
            failure = OpenAiWireErrorResults.AuthenticationFailed(
                "Invalid API key.",
                code: "invalid_api_key");
            return false;
        }

        failure = null;
        return true;
    }

    private static string? ReadApiKey(HttpContext httpContext)
    {
        var apiKeyHeader = httpContext.Request.Headers[PublishedGuideAuthService.ApiKeyHeaderName].ToString();
        if (!string.IsNullOrWhiteSpace(apiKeyHeader))
        {
            return apiKeyHeader;
        }

        var anthropicApiKeyHeader = httpContext.Request.Headers["x-api-key"].ToString();
        if (!string.IsNullOrWhiteSpace(anthropicApiKeyHeader))
        {
            return anthropicApiKeyHeader;
        }

        var authHeader = httpContext.Request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Bearer ".Length..].Trim();
        }

        return null;
    }

    private static string ResolveExternalRequestId(HttpContext httpContext) =>
        httpContext.TraceIdentifier ?? string.Empty;
}
