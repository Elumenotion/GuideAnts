using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.DataModel;
using GuideAntsApi.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models.Settings;
using GuideAntsApi.Services.Bootstrap;
using GuideAntsApi.Settings;

namespace GuideAntsApi.Endpoints.Settings;

public static class SettingsCoreEndpoints
{
    public static void MapSettingsCoreEndpoints(this WebApplication app)
    {
        var group = SettingsGroupFactory.MapCoreGroup(app);

        group.MapGet("/sections", async (
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var sections = await settingsService.GetSectionSummariesAsync(cancellationToken);
            return Results.Ok(sections);
        })
        .WithName("GetSettingsSections")
        .Produces<IReadOnlyList<SettingsSectionSummaryDto>>(StatusCodes.Status200OK);

        group.MapGet("/schema", async (
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var schema = await settingsService.GetSchemaAsync(cancellationToken);
            return Results.Ok(schema);
        })
        .WithName("GetSettingsSchema")
        .Produces<SettingsSchemaDto>(StatusCodes.Status200OK);

        group.MapGet("/readiness", async (
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var readiness = await settingsService.GetReadinessAsync(cancellationToken);
            return Results.Ok(readiness);
        })
        .WithName("GetSettingsReadiness")
        .Produces<SettingsReadinessDto>(StatusCodes.Status200OK);

        group.MapGet("/sections/{sectionName}", async (
            string sectionName,
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var section = await settingsService.GetSectionAsync(sectionName, cancellationToken);
            return section == null ? Results.NotFound() : Results.Ok(section);
        })
        .WithName("GetSettingsSection")
        .Produces<SettingsSectionDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/sections/{sectionName}", async (
            string sectionName,
            [FromBody] UpdateSettingsSectionRequest request,
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var result = await settingsService.UpdateSectionAsync(sectionName, request, cancellationToken);
            if (result.ConcurrencyConflict)
            {
                return Results.Conflict(new { error = "Section was modified by another request. Refresh and try again." });
            }

            if (result.ValidationErrors.Count > 0)
            {
                return Results.BadRequest(new { errors = result.ValidationErrors });
            }

            return result.Section == null ? Results.NotFound() : Results.Ok(result.Section);
        })
        .WithName("UpdateSettingsSection")
        .Produces<SettingsSectionDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        const string chatDefaultsSectionName = "ChatDefaults";

        group.MapGet("/chat-defaults", async (
            IApplicationSettingsService settingsService,
            CancellationToken cancellationToken) =>
        {
            var section = await settingsService.GetSectionAsync(chatDefaultsSectionName, cancellationToken);
            return section is null
                ? Results.NotFound()
                : Results.Ok(SettingsChatDefaultsMapper.MapChatDefaults(section));
        })
        .WithName("GetChatDefaults")
        .Produces<ChatDefaultsDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/chat-defaults", async (
            [FromBody] UpdateChatDefaultsRequest request,
            IApplicationSettingsService settingsService,
            GuideAntsApi.Services.Bootstrap.IGlobalDefaultLlamaReconciler globalDefaultLlamaReconciler,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            // Capture the pre-save section so we can detect whether anything the
            // llama runtime cares about actually changed. Only the default model id
            // and the "override all models" flag decide the desired loaded set, so a
            // temperature, sampling, or reasoning edit must not contact the node at
            // all. Whether the change means "sweep" or "load only" is decided by the
            // reconciler, not here.
            var oldSection = await settingsService.GetSectionAsync(chatDefaultsSectionName, cancellationToken);

            var update = new UpdateSettingsSectionRequest(request.RowVersion, SettingsChatDefaultsMapper.BuildChatDefaultsPayload(request));
            var result = await settingsService.UpdateSectionAsync(chatDefaultsSectionName, update, cancellationToken);
            if (result.ConcurrencyConflict)
            {
                return Results.Conflict(new { error = "Section was modified by another request. Refresh and try again." });
            }

            if (result.ValidationErrors.Count > 0)
            {
                return Results.BadRequest(new { errors = result.ValidationErrors });
            }

            if (result.Section is null)
            {
                return Results.NotFound();
            }

            // Fire whenever the default model id or the override-all flag changes; the
            // reconciler then applies the two distinct rules:
            // - override-all ON: the default is a mandate, so every loaded alias that
            // is not the default is unloaded on every in-use instance, and the
            // default is loaded on its own instance if not loaded.
            // - override-all OFF: the default is only the fallback for entities that
            // name no model of their own (ChatModelResolver "defaulted to"), so it
            // is still loaded on its own instance, but no other loaded alias is
            // touched - unloading there would evict a model some assistant still
            // names as its own.
            // A temperature/sampling/reasoning edit changes neither field, so it fires
            // nothing and can never unload a loaded local model.
            //
            // Run in the background: a settings change must never block on the local AI
            // node. Synchronously awaiting the reconciler made this request hang (up to
            // its verify timeout) while the node was down, which left the settings save
            // and the header-toolbar model switch stuck in a wait state for a service
            // that may never load.
            var (oldDefaultModelId, oldOverrideAll) = LlamaRelevantChatDefaults(oldSection);
            var (newDefaultModelId, newOverrideAll) = LlamaRelevantChatDefaults(result.Section);
            if (!string.Equals(oldDefaultModelId, newDefaultModelId, StringComparison.Ordinal)
                || oldOverrideAll != newOverrideAll)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await globalDefaultLlamaReconciler
                            .ReconcileWithGlobalDefaultAsync(CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        loggerFactory
                            .CreateLogger("ChatDefaultsLlamaReconcile")
                            .LogWarning(ex, "Failed to reconcile llama instances with the new global default after chat-defaults update.");
                    }
                });
            }

            return Results.Ok(SettingsChatDefaultsMapper.MapChatDefaults(result.Section));
        })
        .WithName("UpdateChatDefaults")
        .Produces<ChatDefaultsDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/local-ai/warmup", async (
            ILocalServiceLoadService loadService,
            CancellationToken cancellationToken) =>
        {
            // Compatibility endpoint: performs direct per-service ensure-loaded for
            // every local service with a persisted model ref. No plan.
            var results = await loadService.StartupEnsureAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(results.Select(r => new { r.ServiceId, r.Success, r.Error }));
        })
        .WithName("WarmupLocalAiStack")
        .Produces(StatusCodes.Status200OK);

        group.MapPost("/embeddings/rebuild", async (
            IEmbeddingsRebuildService rebuildService,
            ICurrentUserService currentUser,
            CancellationToken cancellationToken) =>
        {
            var starter = (await currentUser.GetCurrentUserAsync(cancellationToken))?.UserId;
            var result = await rebuildService.RequestRebuildAsync(starter, cancellationToken);
            if (!result.Enqueued)
            {
                return Results.Conflict(new EmbeddingsRebuildConflictResponse(
                    Error: "An embeddings rebuild job is already pending or processing.",
                    JobId: result.JobId,
                    Status: result.Status));
            }

            return Results.Accepted(
                $"/api/settings/embeddings/rebuild/{result.JobId}",
                new EmbeddingsRebuildResponse(result.JobId, result.Status));
        })
        .WithName("RebuildEmbeddings")
        .Produces<EmbeddingsRebuildResponse>(StatusCodes.Status202Accepted)
        .Produces<EmbeddingsRebuildConflictResponse>(StatusCodes.Status409Conflict);

        group.MapGet("/embeddings/rebuild/{jobId:guid}", async (
            Guid jobId,
            IDbContextFactory<ApplicationDbContext> dbFactory,
            CancellationToken cancellationToken) =>
        {
            var rebuildJobType = nameof(RebuildEmbeddingsJob).Replace("Job", string.Empty);
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var job = await db.JobQueue
                .AsNoTracking()
                .Where(j => j.Id == jobId && j.JobType == rebuildJobType)
                .Select(j => new { j.Id, j.Status, j.ErrorMessage, j.UpdatedUtc })
                .FirstOrDefaultAsync(cancellationToken);

            return job is null
                ? Results.NotFound()
                : Results.Ok(new EmbeddingsRebuildStatusResponse(
                    job.Id,
                    job.Status.ToString().ToLowerInvariant(),
                    job.ErrorMessage,
                    job.UpdatedUtc));
        })
        .WithName("GetEmbeddingsRebuildStatus")
        .Produces<EmbeddingsRebuildStatusResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);
    }

    // The two chat-defaults fields that decide the llama runtime's desired loaded
    // set: which model row is the default, and whether that row is a mandate over
    // every chat turn. ChatDefaultsSnapshot already trims and null-normalizes
    // DefaultModelId, so a blank default reads as null (nothing to actuate).
    internal static (string? DefaultModelId, bool OverrideAllChatModels) LlamaRelevantChatDefaults(
        SettingsSectionDto? section)
    {
        var snapshot = ChatDefaultsSnapshot.FromSection(section);
        return (snapshot.DefaultModelId, snapshot.OverrideAllChatModels);
    }
}
