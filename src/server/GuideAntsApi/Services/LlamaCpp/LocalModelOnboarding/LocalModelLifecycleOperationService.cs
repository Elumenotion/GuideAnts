using GuideAntsApi.Services.Auth;
using System.Text.Json;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Settings;
using GuideAntsApi.Services.HuggingFace;
using GuideAntsApi.Services.Routing;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.LlamaCpp.LocalModelOnboarding;

public interface ILocalModelLifecycleOperationService
{
    Task<LocalModelOperation> CreateChangeQuantOperationAsync(
        ChangeQuantImmutableInput immutableInput,
        bool wasLoadedAtStart,
        CancellationToken cancellationToken = default);

    Task<LocalModelOperation> CreateRepairOperationAsync(
        RepairImmutableInput immutableInput,
        bool wasLoadedAtStart,
        CancellationToken cancellationToken = default);

    Task<LocalModelOperation> CreateCustomInstallOperationAsync(
        CustomInstallImmutableInput immutableInput,
        CancellationToken cancellationToken = default);

    Task<LlamaOperationStatusDto> ReconcileLifecycleOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task ReconcileInFlightLifecycleOperationsAsync(CancellationToken cancellationToken = default);
}

public sealed class LocalModelLifecycleOperationService : ILocalModelLifecycleOperationService
{
    private static readonly HashSet<string> ActiveDownloadStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "queued",
        "resolvingFiles",
        "downloading",
        "validating",
        "registeringAlias",
    };

    private readonly ApplicationDbContext _db;
    private readonly ILlamaRuntimeAdminClient _adminClient;
    private readonly IHuggingFaceTokenResolver _tokenResolver;
    private readonly ILlamaServerRuntimeClient _llamaClient;
    private readonly ILlamaRuntimeCoordinator _coordinator;
    private readonly ILogger<LocalModelLifecycleOperationService> _logger;
    private readonly IUserContext? _userContext;

    public LocalModelLifecycleOperationService(
        ApplicationDbContext db,
        ILlamaRuntimeAdminClient adminClient,
        IHuggingFaceTokenResolver tokenResolver,
        ILlamaServerRuntimeClient llamaClient,
        ILlamaRuntimeCoordinator coordinator,
        ILogger<LocalModelLifecycleOperationService> logger,
        IUserContext? userContext = null)
    {
        _db = db;
        _adminClient = adminClient;
        _tokenResolver = tokenResolver;
        _llamaClient = llamaClient;
        _coordinator = coordinator;
        _logger = logger;
        _userContext = userContext;
    }

    public async Task<LocalModelOperation> CreateChangeQuantOperationAsync(
        ChangeQuantImmutableInput immutableInput,
        bool wasLoadedAtStart,
        CancellationToken cancellationToken = default) =>
        await CreateLifecycleOperationAsync(
            LocalModelOperationKinds.ChangeQuant,
            immutableInput.ModelId,
            immutableInput.RouterModelId,
            immutableInput.ToJson(),
            wasLoadedAtStart,
            cancellationToken).ConfigureAwait(false);

    public async Task<LocalModelOperation> CreateRepairOperationAsync(
        RepairImmutableInput immutableInput,
        bool wasLoadedAtStart,
        CancellationToken cancellationToken = default) =>
        await CreateLifecycleOperationAsync(
            LocalModelOperationKinds.Repair,
            immutableInput.ModelId,
            immutableInput.RouterModelId,
            immutableInput.ToJson(),
            wasLoadedAtStart,
            cancellationToken).ConfigureAwait(false);

    public async Task<LocalModelOperation> CreateCustomInstallOperationAsync(
        CustomInstallImmutableInput immutableInput,
        CancellationToken cancellationToken = default) =>
        await CreateLifecycleOperationAsync(
            LocalModelOperationKinds.CustomInstall,
            immutableInput.CatalogModelId,
            immutableInput.RouterModelId,
            immutableInput.ToJson(),
            wasLoadedAtStart: false,
            cancellationToken).ConfigureAwait(false);

    public async Task<LlamaOperationStatusDto> ReconcileLifecycleOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var operation = await _db.LocalModelOperations
            .SingleOrDefaultAsync(o => o.OperationId == operationId, cancellationToken)
            .ConfigureAwait(false);

        if (operation is null)
        {
            throw new InvalidOperationException($"Operation '{operationId:D}' was not found.");
        }

        var journalSnapshot = await ReconcileOperationAsync(operation, cancellationToken).ConfigureAwait(false);
        return MapStatus(operation, journalSnapshot);
    }

    public async Task ReconcileInFlightLifecycleOperationsAsync(CancellationToken cancellationToken = default)
    {
        var operations = await _db.LocalModelOperations
            .Where(o => o.OperationKind != LocalModelOperationKinds.CuratedInstall
                        && !LocalModelOperationStatuses.Terminal.Contains(o.Status))
            .OrderBy(o => o.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var operation in operations)
        {
            try
            {
                await ReconcileOperationAsync(operation, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reconcile lifecycle operation {OperationId}.", operation.OperationId);
            }
        }
    }

    private async Task<LocalModelOperation> CreateLifecycleOperationAsync(
        string kind,
        string modelId,
        string routerModelId,
        string immutableInputJson,
        bool wasLoadedAtStart,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var sideEffects = new LifecycleSideEffects { WasLoadedAtStart = wasLoadedAtStart };
        var operation = new LocalModelOperation
        {
            OperationId = Guid.NewGuid(),
            OperationKind = kind,
            ModelId = modelId,
            RouterModelId = routerModelId,
            ImmutableInputJson = immutableInputJson,
            Status = "queued",
            CurrentStep = "queued",
            CompletedSideEffectsJson = SerializeSideEffects(sideEffects),
            CreatedUtc = now,
            UpdatedUtc = now,
            StartedByUserId = CurrentUserService.ResolveUserId(_userContext?.Principal),
            RowVersion = [1, 0, 0, 0, 0, 0, 0, 0],
        };

        _db.LocalModelOperations.Add(operation);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return operation;
    }

    private async Task<OperationJournalSnapshot?> ReconcileOperationAsync(LocalModelOperation operation, CancellationToken cancellationToken)
    {
        if (LocalModelOperationStatuses.IsTerminal(operation.Status))
        {
            return null;
        }

        var sideEffects = ParseSideEffects(operation.CompletedSideEffectsJson);
        var alias = operation.RouterModelId ?? string.Empty;

        if (string.Equals(operation.Status, "loadRestore", StringComparison.OrdinalIgnoreCase))
        {
            await TryLoadRestoreAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(operation.Status, "obsoleteCleanup", StringComparison.OrdinalIgnoreCase))
        {
            await TryObsoleteCleanupAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(operation.Status, "provenanceFinalization", StringComparison.OrdinalIgnoreCase))
        {
            await TryProvenanceFinalizationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(operation.Status, "queued", StringComparison.OrdinalIgnoreCase)
            && !sideEffects.DownloadStarted)
        {
            await BeginQueuedOperationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var journal = await _adminClient
            .GetDownloadStatusAsync(operation.OperationId.ToString("D"), cancellationToken)
            .ConfigureAwait(false);

        if (journal is null)
        {
            if (sideEffects.DownloadStarted)
            {
                // Journal can disappear after a successful download. Verify the router
                // already holds the expected artifacts before failing the operation —
                // otherwise a completed change-quant bricks the alias forever.
                if (await TryAdvanceCompletedDownloadWithoutJournalAsync(
                        operation,
                        sideEffects,
                        cancellationToken)
                    .ConfigureAwait(false))
                {
                    return null;
                }

                await MarkFailedAsync(
                    operation,
                    "INSTALL_STEP_FAILED",
                    "Llama-admin lost the download operation journal.",
                    "Retry the operation or repair the runtime service.",
                    cancellationToken).ConfigureAwait(false);
            }

            return null;
        }

        if (string.Equals(journal.Status, "failed", StringComparison.OrdinalIgnoreCase))
        {
            await MarkFailedAsync(
                operation,
                journal.Error?.Code ?? "INSTALL_STEP_FAILED",
                journal.ErrorMessage ?? journal.Error?.Message ?? "Download failed.",
                journal.Error?.Remediation ?? "Review the error and retry.",
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        var journalSnapshot = OperationJournalSnapshot.FromJournal(journal);
        operation.CurrentStep = journal.Status;
        operation.UpdatedUtc = DateTime.UtcNow;

        if (!string.Equals(journal.Status, "completed", StringComparison.OrdinalIgnoreCase))
        {
            operation.Status = journal.Status;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return journalSnapshot;
        }

        await AdvanceToProvenanceFinalizationAsync(operation, sideEffects, cancellationToken)
            .ConfigureAwait(false);
        return journalSnapshot;
    }

    /// <summary>
    /// When llama-admin no longer has the download journal, treat the download as
    /// complete only if the router alias already points at the expected model files.
    /// </summary>
    private async Task<bool> TryAdvanceCompletedDownloadWithoutJournalAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        bool verified;
        try
        {
            verified = await IsDownloadOutcomePresentOnRouterAsync(operation, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not verify router outcome for lifecycle operation {OperationId} after journal loss.",
                operation.OperationId);
            return false;
        }

        if (!verified)
        {
            return false;
        }

        _logger.LogInformation(
            "Lifecycle operation {OperationId} journal is gone but router already has expected artifacts; finalizing.",
            operation.OperationId);

        await AdvanceToProvenanceFinalizationAsync(operation, sideEffects, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    private async Task AdvanceToProvenanceFinalizationAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        sideEffects.ArtifactsActivated = true;
        sideEffects.AliasRegistered = true;
        operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
        operation.Status = "provenanceFinalization";
        operation.CurrentStep = "provenanceFinalization";
        operation.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await TryProvenanceFinalizationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> IsDownloadOutcomePresentOnRouterAsync(
        LocalModelOperation operation,
        CancellationToken cancellationToken)
    {
        var request = BuildExactDownloadRequest(operation);
        if (request.ModelFiles.Count == 0 || string.IsNullOrWhiteSpace(request.Alias))
        {
            return false;
        }

        var entries = await _adminClient.GetRouterEntriesAsync(cancellationToken).ConfigureAwait(false);
        var entry = entries.Entries.FirstOrDefault(
            e => string.Equals(e.Alias, request.Alias, StringComparison.Ordinal));
        if (entry is null || !entry.HasModelFile || string.IsNullOrWhiteSpace(entry.ModelPath))
        {
            return false;
        }

        foreach (var modelFile in request.ModelFiles)
        {
            if (entry.ModelPath.IndexOf(modelFile, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
        }

        if (request.MmprojFiles.Count > 0)
        {
            if (!entry.HasMmprojFile || string.IsNullOrWhiteSpace(entry.MmprojPath))
            {
                return false;
            }

            foreach (var mmprojFile in request.MmprojFiles)
            {
                if (entry.MmprojPath.IndexOf(mmprojFile, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private async Task BeginQueuedOperationAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        var alias = operation.RouterModelId ?? string.Empty;
        var handle = await _coordinator.AcquireAliasLockAsync(alias, cancellationToken).ConfigureAwait(false);
        await using var _ = handle;

        if (sideEffects.WasLoadedAtStart && !sideEffects.UnloadedForOperation)
        {
            try
            {
                await _llamaClient.UnloadModelAsync(alias, cancellationToken).ConfigureAwait(false);
                sideEffects.UnloadedForOperation = true;
                operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await MarkFailedAsync(
                    operation,
                    LocalModelLifecycleErrorCodes.LoadRestoreFailed,
                    $"Failed to unload alias before lifecycle operation: {ex.Message}",
                    "Unload the alias manually and retry.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        var exactRequest = BuildExactDownloadRequest(operation);
        try
        {
            var download = await _adminClient
                .StartExactDownloadAsync(exactRequest, _tokenResolver.Resolve(), cancellationToken)
                .ConfigureAwait(false);

            sideEffects.DownloadStarted = true;
            operation.Status = download.Status;
            operation.CurrentStep = download.Status;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
            operation.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (LlamaRuntimeAdminConflictException ex)
        {
            if (!string.Equals(ex.ExistingOperation.OperationId, operation.OperationId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                await MarkFailedAsync(
                    operation,
                    "ROUTER_ALIAS_TAKEN",
                    ex.Message,
                    "Wait for the conflicting operation to finish.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            sideEffects.DownloadStarted = true;
            operation.Status = ex.ExistingOperation.Status;
            operation.CurrentStep = ex.ExistingOperation.Status;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
            operation.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TryProvenanceFinalizationAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        if (!sideEffects.ArtifactsActivated || !sideEffects.AliasRegistered)
        {
            await MarkFailedAsync(
                operation,
                "INSTALL_STEP_FAILED",
                "Provenance finalization requires completed artifacts and alias registration.",
                "Wait for router registration to complete, then retry.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            if (string.Equals(operation.OperationKind, LocalModelOperationKinds.ChangeQuant, StringComparison.OrdinalIgnoreCase))
            {
                await CommitChangeQuantProvenanceAsync(operation, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(operation.OperationKind, LocalModelOperationKinds.Repair, StringComparison.OrdinalIgnoreCase))
            {
                await CommitRepairProvenanceAsync(operation, cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(operation.OperationKind, LocalModelOperationKinds.CustomInstall, StringComparison.OrdinalIgnoreCase))
            {
                await CommitCustomInstallProvenanceAsync(operation, cancellationToken).ConfigureAwait(false);
            }

            sideEffects.ProvenanceCommitted = true;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);

            if (string.Equals(operation.OperationKind, LocalModelOperationKinds.ChangeQuant, StringComparison.OrdinalIgnoreCase))
            {
                // GuideAntsApi installation provenance is the sole selection authority.
                // Apply that selection to the router before any load-restore — do not trust
                // download-side alias registration or leftover executor state.
                await ApplyRouterSelectionFromChangeQuantAsync(operation, cancellationToken)
                    .ConfigureAwait(false);
                sideEffects.AliasRegistered = true;
                operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
                operation.Status = "loadRestore";
            }
            else
            {
                operation.Status =
                    sideEffects.ObsoletePaths.Count > 0 ? "obsoleteCleanup" : "loadRestore";
            }

            operation.CurrentStep = operation.Status;
            operation.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(
                operation,
                CuratedInstallErrorCodes.CatalogFinalization,
                ex.Message,
                "Retry the operation status endpoint to finalize provenance without re-downloading.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (operation.Status == "obsoleteCleanup")
        {
            await TryObsoleteCleanupAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await TryLoadRestoreAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CommitChangeQuantProvenanceAsync(LocalModelOperation operation, CancellationToken cancellationToken)
    {
        var input = ChangeQuantImmutableInput.Deserialize(operation.ImmutableInputJson);
        var installation = await _db.LocalModelInstallations
            .SingleAsync(i => i.ModelId == input.ModelId, cancellationToken)
            .ConfigureAwait(false);

        installation.QuantId = input.NewQuantId;
        installation.QuantLabel = input.NewQuantLabel;
        installation.ResolvedRevision = input.ResolvedRevision;
        installation.ModelArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(
            input.TargetDirectory,
            input.ModelFiles);
        installation.ProjectorArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(
            input.TargetDirectory,
            input.MmprojFiles);
        installation.CompanionArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(
            input.TargetDirectory,
            input.CompanionFiles);
        installation.RouterPresetSnapshotJson = JsonSerializer.Serialize(input.RouterPreset);
        installation.UpdatedUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the router alias model/mmproj paths from API-owned change-quant input.
    /// Executor inventory and prior loads are not authoritative for which quant is active.
    /// </summary>
    private async Task ApplyRouterSelectionFromChangeQuantAsync(
        LocalModelOperation operation,
        CancellationToken cancellationToken)
    {
        var input = ChangeQuantImmutableInput.Deserialize(operation.ImmutableInputJson);
        if (input.ModelFiles.Count == 0 || string.IsNullOrWhiteSpace(input.RouterModelId))
        {
            throw new InvalidOperationException(
                "Change-quant provenance is missing model files or router alias.");
        }

        var target = input.TargetDirectory.Trim().Trim('/');
        var modelFile = Path.GetFileName(input.ModelFiles[0].Replace('\\', '/'));
        var modelPath = $"/models-local/llama/{target}/{modelFile}";
        var mmprojPath = string.Empty;
        if (input.MmprojFiles.Count > 0)
        {
            var mmprojFile = Path.GetFileName(input.MmprojFiles[0].Replace('\\', '/'));
            mmprojPath = $"/models-local/llama/{target}/{mmprojFile}";
        }

        await _adminClient
            .AddOrUpdateRouterEntryAsync(input.RouterModelId, modelPath, mmprojPath, cancellationToken)
            .ConfigureAwait(false);

        if (!await IsDownloadOutcomePresentOnRouterAsync(operation, cancellationToken).ConfigureAwait(false))
        {
            // A concurrent router-entry writer (e.g. a catalog-editor Save) may have moved
            // the alias between our registration and this verification. Provenance was
            // committed before this point, so re-assert our selection once and verify
            // again before declaring the operation failed.
            _logger.LogWarning(
                "Router alias '{Alias}' did not point at quant file '{ModelFile}' after change-quant registration; re-asserting from committed provenance.",
                input.RouterModelId, modelFile);
            await _adminClient
                .AddOrUpdateRouterEntryAsync(input.RouterModelId, modelPath, mmprojPath, cancellationToken)
                .ConfigureAwait(false);

            if (!await IsDownloadOutcomePresentOnRouterAsync(operation, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"Router alias '{input.RouterModelId}' does not point at the API-selected quant file '{modelFile}'.");
            }
        }
    }

    private async Task CommitRepairProvenanceAsync(LocalModelOperation operation, CancellationToken cancellationToken)
    {
        var input = RepairImmutableInput.Deserialize(operation.ImmutableInputJson);
        var installation = await _db.LocalModelInstallations
            .SingleAsync(i => i.ModelId == input.ModelId, cancellationToken)
            .ConfigureAwait(false);

        installation.RouterPresetSnapshotJson = JsonSerializer.Serialize(input.RouterPreset);
        installation.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task CommitCustomInstallProvenanceAsync(LocalModelOperation operation, CancellationToken cancellationToken)
    {
        var input = CustomInstallImmutableInput.Deserialize(operation.ImmutableInputJson);
        var existingModel = await _db.Models.AnyAsync(m => m.ModelId == input.CatalogModelId, cancellationToken).ConfigureAwait(false);
        if (existingModel)
        {
            return;
        }

        var now = DateTime.UtcNow;
        _db.Models.Add(new Model
        {
            ModelId = input.CatalogModelId,
            DisplayName = input.CatalogDisplayName,
            Provider = "llama-cpp",
            Description = input.CatalogDescription,
            ReasoningChoicesJson = input.ReasoningChoicesJson,
            RuntimeConfigJson = LocalRuntimeConfigurationParser.SerializeCanonical(
                new LocalRuntimeConfiguration(input.RouterModelId)),
            CombineSystemAndDeveloperMessages = input.CombineSystemAndDeveloperMessages,
            ThoughtBlockPattern = input.ThoughtBlockPattern,
            SamplingParametersJson = input.SamplingParametersJson,
            ThinkingControlJson = input.ThinkingControlJson,
            RequestFieldsWhenToolsPresentJson = input.RequestFieldsWhenToolsPresentJson,
            IsActive = input.CatalogIsActive,
            DisplayOrder = input.CatalogDisplayOrder,
            Created = now,
            Updated = now,
        });

        _db.LocalModelInstallations.Add(new LocalModelInstallation
        {
            ModelId = input.CatalogModelId,
            ManagementMode = "operatorManaged",
            Repository = input.Repository,
            RequestedRevision = input.RequestedRevision,
            ResolvedRevision = input.ResolvedRevision,
            RouterModelId = input.RouterModelId,
            TargetDirectory = input.TargetDirectory,
            ModelArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(input.TargetDirectory, input.ModelFiles),
            ProjectorArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(input.TargetDirectory, input.MmprojFiles),
            CompanionArtifactsJson = InstallationArtifactRecords.SerializeFromPaths(input.TargetDirectory, input.CompanionFiles),
            RouterPresetSnapshotJson = JsonSerializer.Serialize(input.RouterPreset),
            CreatedUtc = now,
            UpdatedUtc = now,
            RowVersion = [1, 0, 0, 0, 0, 0, 0, 0],
        });

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task TryObsoleteCleanupAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        // Change-quant must never delete sibling quants that are simply not active.
        // Legacy rows may still carry status obsoleteCleanup or listed paths.
        if (string.Equals(operation.OperationKind, LocalModelOperationKinds.ChangeQuant, StringComparison.OrdinalIgnoreCase))
        {
            sideEffects.ObsoletePaths = [];
            sideEffects.ObsoleteCleanupCompleted = true;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
            operation.Status = "loadRestore";
            operation.CurrentStep = "loadRestore";
            operation.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await TryLoadRestoreAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (sideEffects.ObsoleteCleanupCompleted || sideEffects.ObsoletePaths.Count == 0)
        {
            operation.Status = "loadRestore";
            operation.CurrentStep = "loadRestore";
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await TryLoadRestoreAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            var input = ChangeQuantImmutableInput.Deserialize(operation.ImmutableInputJson);
            await _adminClient
                .DeleteObsoleteArtifactPathsAsync(input.TargetDirectory, sideEffects.ObsoletePaths, cancellationToken)
                .ConfigureAwait(false);
            sideEffects.ObsoleteCleanupCompleted = true;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
            operation.Status = "loadRestore";
            operation.CurrentStep = "loadRestore";
            operation.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await TryLoadRestoreAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(
                operation,
                LocalModelLifecycleErrorCodes.ObsoleteCleanupFailed,
                ex.Message,
                "Artifacts are active; remove obsolete files manually and mark operation complete.",
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TryLoadRestoreAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        if (!sideEffects.WasLoadedAtStart)
        {
            await CompleteOperationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (sideEffects.LoadRestored)
        {
            await CompleteOperationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
            return;
        }

        var alias = operation.RouterModelId ?? string.Empty;
        try
        {
            if (string.Equals(operation.OperationKind, LocalModelOperationKinds.ChangeQuant, StringComparison.OrdinalIgnoreCase)
                && !await IsDownloadOutcomePresentOnRouterAsync(operation, cancellationToken).ConfigureAwait(false))
            {
                await ApplyRouterSelectionFromChangeQuantAsync(operation, cancellationToken)
                    .ConfigureAwait(false);
            }

            await _llamaClient.LoadModelAsync(alias, cancellationToken).ConfigureAwait(false);
            sideEffects.LoadRestored = true;
            operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
            await CompleteOperationAsync(operation, sideEffects, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(
                operation,
                LocalModelLifecycleErrorCodes.LoadRestoreFailed,
                $"Artifacts and provenance are committed but reload failed: {ex.Message}",
                "Load the alias manually from runtime inventory.",
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CompleteOperationAsync(
        LocalModelOperation operation,
        LifecycleSideEffects sideEffects,
        CancellationToken cancellationToken)
    {
        operation.Status = "completed";
        operation.CurrentStep = "completed";
        operation.CompletedUtc = DateTime.UtcNow;
        operation.UpdatedUtc = DateTime.UtcNow;
        operation.ErrorCode = null;
        operation.ErrorMessage = null;
        operation.Remediation = null;
        operation.CompletedSideEffectsJson = SerializeSideEffects(sideEffects);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ExactStartModelDownloadRequest BuildExactDownloadRequest(LocalModelOperation operation)
    {
        return operation.OperationKind switch
        {
            LocalModelOperationKinds.ChangeQuant => ChangeQuantImmutableInput
                .Deserialize(operation.ImmutableInputJson)
                .ToExactDownloadRequest(operation.OperationId),
            LocalModelOperationKinds.Repair => RepairImmutableInput
                .Deserialize(operation.ImmutableInputJson)
                .ToExactDownloadRequest(operation.OperationId),
            LocalModelOperationKinds.CustomInstall => CustomInstallImmutableInput
                .Deserialize(operation.ImmutableInputJson)
                .ToExactDownloadRequest(operation.OperationId),
            _ => throw new InvalidOperationException($"Unsupported lifecycle operation kind '{operation.OperationKind}'."),
        };
    }

    private async Task MarkFailedAsync(
        LocalModelOperation operation,
        string code,
        string message,
        string remediation,
        CancellationToken cancellationToken)
    {
        operation.Status = "failed";
        operation.CurrentStep = "failed";
        operation.ErrorCode = code;
        operation.ErrorMessage = message;
        operation.Remediation = remediation;
        operation.UpdatedUtc = DateTime.UtcNow;
        operation.CompletedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record OperationJournalSnapshot(double? Progress, string? LogLine)
    {
        public static OperationJournalSnapshot FromJournal(ModelDownloadOperationDto journal) =>
            new(journal.Progress, journal.LogLine ?? journal.ErrorMessage);
    }

    private static LlamaOperationStatusDto MapStatus(
        LocalModelOperation operation,
        OperationJournalSnapshot? journalSnapshot = null)
    {
        var sideEffects = ParseSideEffects(operation.CompletedSideEffectsJson);
        AddModelErrorDto? error = null;
        if (!string.IsNullOrWhiteSpace(operation.ErrorCode))
        {
            error = new AddModelErrorDto(
                operation.ErrorCode,
                operation.CurrentStep ?? operation.Status,
                operation.ErrorMessage ?? "Operation failed.",
                operation.Remediation);
        }

        return new LlamaOperationStatusDto(
            OperationId: operation.OperationId.ToString("D"),
            Status: operation.Status,
            Stage: operation.CurrentStep ?? operation.Status,
            RouterModelId: operation.RouterModelId ?? string.Empty,
            Progress: journalSnapshot?.Progress,
            ErrorMessage: operation.ErrorMessage,
            LogLine: journalSnapshot?.LogLine ?? operation.ErrorMessage,
            CompletedSideEffects: new LlamaOperationCompletedSideEffectsDto(
                sideEffects.DownloadStarted,
                sideEffects.ArtifactsActivated,
                sideEffects.AliasRegistered,
                sideEffects.ProvenanceCommitted),
            Error: error,
            InstallationModelId: sideEffects.ProvenanceCommitted ? operation.ModelId : null);
    }

    private static LifecycleSideEffects ParseSideEffects(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<LifecycleSideEffects>(json, SideEffectsJsonOptions)
                ?? new LifecycleSideEffects();
        }
        catch (JsonException)
        {
            return new LifecycleSideEffects();
        }
    }

    private static string SerializeSideEffects(LifecycleSideEffects sideEffects) =>
        JsonSerializer.Serialize(sideEffects, SideEffectsJsonOptions);

    private static readonly JsonSerializerOptions SideEffectsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed class LifecycleSideEffects
    {
        public bool WasLoadedAtStart { get; set; }
        public bool UnloadedForOperation { get; set; }
        public bool DownloadStarted { get; set; }
        public bool ArtifactsActivated { get; set; }
        public bool AliasRegistered { get; set; }
        public bool ProvenanceCommitted { get; set; }
        public bool ObsoleteCleanupCompleted { get; set; }
        public bool LoadRestored { get; set; }
        public List<string> ObsoletePaths { get; set; } = [];
    }
}
