using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.EnvironmentVariables;
using GuideAntsApi.Services.LlamaCpp;
using GuideAntsApi.Services.Mcp;
using GuideAntsApi.Services.SystemGuide;
using GuideAntsApi.Settings;
using AntRunner.ToolCalling.Functions;
using Microsoft.Extensions.Options;
using GuideAntsApi.Services.Guides.Skills;
using GuideAntsApi.Services.SandboxWireApi;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Services.Guides;

public class GuidesService(
    ApplicationDbContext context,
    MarkdownExtractionService markdownExtractionService,
    IOptionsMonitor<SettingsSecretsOptions> settingsSecretsOptions,
    ISystemGuideCatalogFilter systemGuideCatalogFilter,
    IMcpSandboxSetupStagingService mcpSandboxSetupStagingService,
    IAssistantSkillMetaSync assistantSkillMetaSync,
    ISandboxWireCycleDetector sandboxWireCycleDetector,
    ILogger<GuidesService> logger,
    ICurrentUserService? currentUserService = null) : IGuidesService
{
    private readonly ApplicationDbContext _context = context;
    private readonly MarkdownExtractionService _markdownExtractionService = markdownExtractionService;
    private readonly IOptionsMonitor<SettingsSecretsOptions> _settingsSecretsOptions = settingsSecretsOptions;
    private readonly ISystemGuideCatalogFilter _systemGuideCatalogFilter = systemGuideCatalogFilter;
    private readonly IMcpSandboxSetupStagingService _mcpSandboxSetupStagingService = mcpSandboxSetupStagingService;
    private readonly IAssistantSkillMetaSync _assistantSkillMetaSync = assistantSkillMetaSync;
    private readonly ISandboxWireCycleDetector _sandboxWireCycleDetector = sandboxWireCycleDetector;
    private readonly ILogger<GuidesService> _logger = logger;
    private readonly ICurrentUserService? _currentUserService = currentUserService;

    private static readonly JsonSerializerOptions JsonCaseInsensitiveOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions JsonCamelCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions JsonIndentedOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>
    /// One guard for every guide/assistant write and read-by-id. Global scope
    /// (teamId == null) requires the caller to be a global Admin; team scope
    /// requires team role Owner. Throws NotFoundException (404) for a missing
    /// caller or any non-owner, so existence is not leaked.
    /// </summary>
    private async Task<CurrentUserContext> EnsureGuideManageAccessAsync(Guid? teamId, CancellationToken ct = default)
    {
        if (_currentUserService == null)
        {
            // No caller context injected (unit tests / seeders): global scope
            // only. Team scope still requires a real caller check.
            if (teamId != null)
            {
                throw new NotFoundException("Caller context is unavailable.");
            }

            return new CurrentUserContext(Guid.Empty, string.Empty, string.Empty, Role.Admin, false, Guid.Empty, null);
        }

        var caller = await _currentUserService.GetCurrentUserAsync(ct);
        if (caller == null)
        {
            throw new NotFoundException("Caller not found.");
        }

        if (teamId == null)
        {
            if (caller.Role != Role.Admin)
            {
                throw new NotFoundException("Only a global admin may manage global guides.");
            }
            return caller;
        }

        var isOwner = await _context.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.UserId == caller.UserId && m.TeamId == teamId.Value && m.Role == TeamRole.Owner, ct);
        if (!isOwner)
        {
            throw new NotFoundException("Caller is not a team owner for this team.");
        }

        return caller;
    }

    private async Task EnsureNameAvailableInScopeAsync(Guid? teamId, string name, Guid? excludeId, CancellationToken ct = default)
    {
        var exists = await _context.Assistants
            .AsNoTracking()
            .AnyAsync(a =>
                a.Name.ToLower() == name.ToLower()
                && (excludeId == null || a.Id != excludeId.Value)
                && (teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value), ct);
        if (exists)
        {
            throw new InvalidOperationException($"A guide or assistant named '{name}' already exists in this scope.");
        }
    }

    private async Task ValidateCrewScopeAsync(Guid? teamId, IReadOnlyList<Guid>? crewMemberIds, CancellationToken ct = default)
    {
        if (crewMemberIds == null || crewMemberIds.Count == 0)
        {
            return;
        }

        var crew = await _context.Assistants
            .AsNoTracking()
            .Where(a => crewMemberIds.Contains(a.Id))
            .Select(a => new { a.Id, a.OwnerTeamId })
            .ToListAsync(ct);

        if (crew.Count != crewMemberIds.Count)
        {
            throw new InvalidOperationException("One or more crew members do not exist.");
        }

        foreach (var member in crew)
        {
            var allowed = teamId == null
                ? member.OwnerTeamId == null
                : member.OwnerTeamId == null || member.OwnerTeamId == teamId.Value;
            if (!allowed)
            {
                throw new InvalidOperationException("Crew members must be global or owned by the same team.");
            }
        }
    }

    private static bool InScope(Assistant a, Guid? teamId) =>
        teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value;

    /// <summary>
    /// Load a row only when it belongs to the requested scope; null otherwise.
    /// </summary>
    private async Task<Assistant?> LoadInScopeAsync(Guid id, AssistantKind kind, Guid? teamId, CancellationToken ct = default)
    {
        return await _context.Assistants
            .Where(a => a.Id == id && a.Kind == kind
                && (teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value))
            .FirstOrDefaultAsync(ct);
    }

    #region Guides

    public async Task<IEnumerable<GuideDto>> GetGuidesAsync(Guid? teamId = null, Guid? projectId = null)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var hiddenGuideIds = await _systemGuideCatalogFilter.GetHiddenGuideIdsForCatalogAsync(projectId);

        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Guide && !hiddenGuideIds.Contains(a.Id)
                && (teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value))
            .OrderBy(a => a.Created)
            .Select(a => new GuideDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/guides/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.CrewMembers.Select(ga => ga.AssistantId).Distinct().Count(),
                a.Created,
                a.Updated
            ))
            .ToListAsync();
    }

    public async Task<IEnumerable<ProjectGuideDto>> GetProjectGuidesAsync(Guid projectId, Guid? teamId)
    {
        var hiddenGuideIds = await _systemGuideCatalogFilter.GetHiddenGuideIdsForCatalogAsync(projectId);
        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Guide && !hiddenGuideIds.Contains(a.Id)
                && (a.OwnerTeamId == null || (teamId.HasValue && a.OwnerTeamId == teamId.Value)))
            .OrderBy(a => a.Created)
            .Select(a => new ProjectGuideDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/guides/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.CrewMembers.Select(ga => ga.AssistantId).Distinct().Count(),
                a.Created,
                a.Updated,
                a.OwnerTeamId))
            .ToListAsync();
    }

    public async Task<IEnumerable<ProjectAssistantDto>> GetProjectAssistantsAsync(Guid projectId, Guid? teamId)
    {
        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Assistant
                && (a.OwnerTeamId == null || (teamId.HasValue && a.OwnerTeamId == teamId.Value)))
            .OrderBy(a => a.Name)
            .Select(a => new ProjectAssistantDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/assistants/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.GuideMemberships.Select(ga => ga.Guide.Name).ToList(),
                a.Created,
                a.Updated,
                a.OwnerTeamId))
            .ToListAsync();
    }

    public async Task<GuideDetailsDto?> GetGuideAsync(Guid? teamId, Guid guideId, Guid? projectId = null)
    {
        await EnsureGuideManageAccessAsync(teamId);
        // Scalar guide row only (no collection includes) - eliminates the flat multi-collection
        // JOIN that produced the cartesian product (files x context options x crew x tools),
        // which duplicated every BLOB (file ContentBytes, crew avatars, Instructions) across
        // every product row on each request. Each relation is now loaded by its own
        // single-table query pulling only the columns the DTOs need.
        // Team context also READS global rows (R2/R3): the merged team list shows
        // them and the editor must load one so edit-and-save can copy-on-edit.
        // Writes still reject global rows - UpdateGuideAsync's LoadInScopeAsync is
        // unchanged, so a PUT against a global id in team scope still 404s.
        var guide = await _context.Assistants
            .Include(a => a.Model)
            .Where(a => a.Id == guideId && a.Kind == AssistantKind.Guide
                && (teamId == null ? a.OwnerTeamId == null
                    : (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null)))
            .FirstOrDefaultAsync();

        if (guide == null)
            return null;

        var tools = await _context.AssistantTools
            .Where(t => t.AssistantId == guideId)
            .Select(t => new ToolAssignmentDto(
                t.ToolId,
                t.Tool.ToolType,
                t.Tool.DisplayName,
                false))
            .ToListAsync();

        var contextOptions = await _context.AssistantContextOptions
            .Where(co => co.AssistantId == guideId)
            .Select(co => new ContextOptionDto(
                co.Key,
                co.Value))
            .ToListAsync();

        // Convert OpenApiSchemas to CustomToolDto format
        var customTools = await _context.AssistantOpenApiSchemas
            .Where(s => s.AssistantId == guideId)
            .Select(s => new CustomToolDto(
                s.Name,
                s.SpecificationJson,
                s.ApiHost,
                s.AuthProvider == null ? null : new OpenApiAuthConfigDto(
                    s.AuthProvider!.AuthType,
                    s.AuthProvider.ClientId,
                    s.AuthProvider.Tenant,
                    s.AuthProvider.Scopes.Select(sc => sc.Scope).ToList(),
                    // Never return the actual ValueTemplate (secret) - mask it if present
                    string.IsNullOrEmpty(s.AuthProvider.ValueTemplate) ? null : "••••••••",
                    s.AuthProvider.HeaderName,
                    s.AuthProvider.UserConfigPolicy),
                s.Operations.Select(op => new OpenApiOperationDto(
                    op.Id,
                    op.OperationId,
                    op.Method,
                    op.Path,
                    op.Summary,
                    op.SchemaFragmentJson,
                    op.ToolDefinitionJson)).ToList()))
            .ToListAsync();

        // File metadata only. ContentBytes is never fetched here - FileDto does not carry it,
        // so the old query's 1,664-row duplication of every file blob was pure waste. The
        // FolderKind/manifest predicates are applied client-side (string.Equals/EndsWith with
        // StringComparison are not SQL-translatable), which matches the original in-memory
        // partitioning and is cheap on this small scalar-only set.
        var allFileRows = await _context.AssistantFiles
            .Where(f => f.AssistantId == guideId)
            .Select(f => new
            {
                f.Id,
                f.FolderKind,
                f.VectorStoreName,
                f.RelativePath,
                f.ContentType,
                f.Created
            })
            .ToListAsync();

        var nonSkillFiles = allFileRows
            .Where(f => !string.Equals(f.FolderKind, "Skill", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var skillFileRows = allFileRows
            .Where(f => string.Equals(f.FolderKind, "Skill", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // One batched shadow lookup for all VectorStore files replaces the per-file
        // GetAssistantFileMarkdownShadowAsync calls (each of which opened a new DbContext
        // scope), so markdown-shadow loading no longer scales as N+1.
        var vectorStoreFileIds = nonSkillFiles
            .Where(f => f.FolderKind == "VectorStore")
            .Select(f => f.Id)
            .ToList();
        var shadowsByFileId = vectorStoreFileIds.Count > 0
            ? await _context.AssistantFileMarkdownShadows
                .Where(s => vectorStoreFileIds.Contains(s.OriginalAssistantFileId))
                .ToDictionaryAsync(s => s.OriginalAssistantFileId, s => new AssistantFileMarkdownShadowDto(
                    s.Id,
                    s.OriginalAssistantFileId,
                    s.ContentHash,
                    s.FileSize,
                    s.Status,
                    s.ErrorMessage,
                    s.Created,
                    s.ProcessedAt,
                    s.IsIndexed))
            : new Dictionary<Guid, AssistantFileMarkdownShadowDto>();

        var files = nonSkillFiles
            .Select(f => new FileDto(
                f.Id,
                f.FolderKind,
                f.VectorStoreName,
                f.RelativePath,
                f.ContentType,
                f.Created,
                f.FolderKind == "VectorStore" ? shadowsByFileId.GetValueOrDefault(f.Id) : null))
            .ToList();

        // Skill files: ContentBytes is fetched only for the SKILL.md manifests that
        // SkillDtoBuilder parses for frontmatter and tier-1 resolution (manifest detection
        // uses the same EndsWith("SKILL.md", OrdinalIgnoreCase) predicate as SkillDtoBuilder).
        var manifestIds = skillFileRows
            .Where(f => f.RelativePath.EndsWith("SKILL.md", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Id)
            .ToList();
        var manifestContentById = manifestIds.Count > 0
            ? await _context.AssistantFiles
                .Where(f => manifestIds.Contains(f.Id))
                .Select(f => new { f.Id, f.ContentBytes })
                .ToDictionaryAsync(f => f.Id, f => f.ContentBytes)
            : new Dictionary<Guid, byte[]?>();

        var skillFiles = skillFileRows
            .Select(r => new AssistantFile
            {
                Id = r.Id,
                FolderKind = r.FolderKind,
                VectorStoreName = r.VectorStoreName,
                RelativePath = r.RelativePath,
                ContentType = r.ContentType,
                Created = r.Created,
                ContentBytes = manifestContentById.GetValueOrDefault(r.Id)
            })
            .ToList();

        var skillMetas = await _context.AssistantSkillMetas
            .Where(m => m.AssistantId == guideId)
            .ToListAsync();

        var catalogVersions = await CatalogVersionLookup.ResolveForAsync(_context, skillMetas);
        var skills = SkillDtoBuilder.BuildFromAssistantFiles(
            skillFiles,
            skillMetas,
            catalogCurrentVersions: catalogVersions);

        var conversationStarters = await _context.AssistantConversationStarters
            .Where(cs => cs.AssistantId == guideId)
            .OrderBy(cs => cs.OrderIndex)
            .Select(cs => new ConversationStarterDto(
                cs.Id,
                cs.Prompt,
                cs.OrderIndex))
            .ToListAsync();

        // Crew members: only the scalar columns CrewMemberDto needs (name, avatar-exists,
        // max-tool-call limits). AvatarImageBytes != null is evaluated in the SQL projection
        // (IS NOT NULL), so the avatar payload itself never crosses the wire.
        var crewMembers = await _context.GuideMembers
            .Where(gm => gm.GuideId == guideId)
            .OrderBy(gm => gm.DisplayOrder)
            .Select(gm => new CrewMemberDto(
                gm.AssistantId,
                gm.Assistant.Name,
                gm.Assistant.AvatarImageBytes != null ? $"/api/assistants/{gm.AssistantId}/avatar" : null,
                gm.DisplayOrder ?? 0,
                gm.MaxToolCallsPerInvocation,
                gm.Assistant.MaxToolCallsPerTurn,
                gm.ExcludeCurrentTurnToolContext))
            .ToListAsync();

        var guideDto = new GuideDto(
            guide.Id,
            guide.Name,
            guide.Description ?? string.Empty,
            guide.AvatarImageBytes != null ? $"/api/guides/{guide.Id}/avatar?t={guide.Updated?.Ticks ?? guide.Created.Ticks}" : null,
            guide.ModelId,
            guide.Model?.DisplayName,
            tools.Count + customTools.Sum(s => s.Operations?.Count ?? 0),
            crewMembers.Count,
            guide.Created,
            guide.Updated
        )
        {
            // The editor's copy-on-edit gate (R3) needs the owning scope: null = global,
            // otherwise the owning team. Without this the client always sees null and
            // misroutes team-owned rows into copy-to-team (409 dead-end defect).
            OwnerTeamId = guide.OwnerTeamId
        };

        // Guide has one crew (simplified from multiple crews)
        List<CrewSummaryDto> crews = [new CrewSummaryDto(guide.Id, $"{guide.Name} Crew", crewMembers)];

        // Parse auth providers from AuthConfigJson
        List<AuthProviderDto>? authProviders = null;
        if (!string.IsNullOrWhiteSpace(guide.AuthConfigJson))
        {
            try
            {
                var authConfig = JsonSerializer.Deserialize<AuthConfigManifest>(guide.AuthConfigJson, JsonCaseInsensitiveOptions);
                if (authConfig?.Providers is { Count: > 0 })
                {
                    authProviders = [.. authConfig.Providers.Select(p => new AuthProviderDto(
                        null,
                        p.Id,
                        p.AuthType ?? "oauth",
                        p.ClientId,
                        p.Tenant,
                        p.HeaderName,
                        p.ValueTemplate,
                        p.UserConfigPolicy,
                        p.Scopes
                    ))];
                }
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Failed to parse AuthConfigJson for guide {GuideName}", LogValueSanitizer.Sanitize(guide.Name));
            }
        }

        var environmentVariables = await GetProjectEnvironmentForClientAsync(projectId, guide.Id);

        return new GuideDetailsDto(
            guideDto,
            guide.Instructions,
            guide.HomePageMarkdown,
            guide.Temperature,
            guide.TopP,
            guide.ReasoningEffort,
            tools,
            contextOptions,
            authProviders,
            customTools,
            files,
            conversationStarters,
            crews
        )
        {
            EnvironmentVariables = environmentVariables.Count > 0 ? environmentVariables : null,
            DefaultEnvironmentVariables = EnvironmentVariableConfigSerializer.DeserializeForClient(guide.DefaultEnvironmentConfigJson),
            Skills = skills.Count > 0 ? skills : null,
            SandboxWireApiConfig = DeserializeSandboxWireApiConfig(guide.SandboxWireApiConfigJson),
            MaxToolCallsPerTurn = guide.MaxToolCallsPerTurn
        };
    }

    private static SandboxWireApiConfigDto? DeserializeSandboxWireApiConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<SandboxWireApiConfigDto>(json, JsonCaseInsensitiveOptions);
    }

    private static string? SerializeSandboxWireApiConfig(SandboxWireApiConfigDto? config)
    {
        if (config == null)
        {
            return null;
        }

        return JsonSerializer.Serialize(config, JsonCamelCaseOptions);
    }

    private async Task ValidateSandboxWireApiConfigAsync(Guid ownerGuideId, SandboxWireApiConfigDto? config)
    {
        if (config == null || !config.Enabled)
        {
            return;
        }

        if (SandboxWireTargetMode.Normalize(config.TargetMode) == SandboxWireTargetMode.ProjectApi)
        {
            // Project API mode targets the project's published wire API; there is no
            // assistant target to validate and the project binding is enforced at mint time.
            return;
        }

        if (!config.TargetAssistantId.HasValue)
        {
            throw new InvalidOperationException("Sandbox wire API requires a target assistant when enabled.");
        }

        if (config.TargetAssistantId.Value == ownerGuideId)
        {
            throw new InvalidOperationException("Sandbox wire API target assistant cannot be the owning guide.");
        }

        if (await _sandboxWireCycleDetector.WouldCreateCycleAsync(ownerGuideId, config.TargetAssistantId.Value))
        {
            throw new InvalidOperationException("Sandbox wire API configuration would create a circular reference.");
        }
    }

    // Internal class for deserializing AuthConfigJson
    private sealed class AuthConfigManifest
    {
        public List<AuthProviderManifest> Providers { get; set; } = [];
    }

    private sealed class AuthProviderManifest
    {
        public string Id { get; set; } = string.Empty;
        public string? AuthType { get; set; }
        public string? ClientId { get; set; }
        public string? Tenant { get; set; }
        public List<string>? Scopes { get; set; }
        public string? ValueTemplate { get; set; }
        public string? HeaderName { get; set; }
        public string? UserConfigPolicy { get; set; }
    }

    private static string SerializeAuthProviders(List<AuthProviderDto> providers)
    {
        var manifest = new AuthConfigManifest
        {
            Providers = [.. providers.Select(p => new AuthProviderManifest
            {
                Id = p.ProviderId,
                AuthType = p.AuthType,
                ClientId = p.ClientId,
                Tenant = p.Tenant,
                Scopes = p.Scopes,
                ValueTemplate = p.ValueTemplate,
                HeaderName = p.HeaderName,
                UserConfigPolicy = p.UserConfigPolicy
            })]
        };
        return JsonSerializer.Serialize(manifest, JsonCamelCaseOptions);
    }

    private async Task<List<EnvironmentVariableDto>> GetProjectEnvironmentForClientAsync(Guid? projectId, Guid assistantId)
    {
        if (!projectId.HasValue || projectId.Value == Guid.Empty)
        {
            return [];
        }

        var environmentJson = await _context.ProjectAssistantEnvironments
            .AsNoTracking()
            .Where(environment => environment.ProjectId == projectId.Value && environment.AssistantId == assistantId)
            .Select(environment => environment.EnvironmentConfigJson)
            .FirstOrDefaultAsync();

        return EnvironmentVariableConfigSerializer.DeserializeForClient(environmentJson);
    }

    private async Task StageMcpSandboxSetupIfNeededAsync(
        Guid? projectId,
        Guid guideId,
        IReadOnlyList<CustomToolDto>? customTools)
    {
        if (!projectId.HasValue || projectId.Value == Guid.Empty || customTools is null || customTools.Count == 0)
        {
            return;
        }

        try
        {
            await _mcpSandboxSetupStagingService.StageGuideSandboxSetupAsync(
                projectId.Value,
                guideId,
                customTools);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to stage sandbox MCP setup for guide {GuideId} in project {ProjectId}",
                guideId,
                projectId.Value);
            throw new InvalidOperationException(
                "Failed to stage sandbox MCP package setup. Ensure guideants-ai is reachable and try again.",
                ex);
        }
    }

    private static void ValidateMcpAssistantConstraints(IReadOnlyList<CustomToolDto> customTools)
    {
        ToolSourceValidator.EnsureMcpAssistantConstraintsOrThrow(
            customTools
                .Where(tool => !string.IsNullOrWhiteSpace(tool.Name) && !string.IsNullOrWhiteSpace(tool.OpenApiSpec))
                .Select(tool => (tool.Name, tool.OpenApiSpec))
                .ToList());
    }

    private async Task SaveProjectEnvironmentAsync(
        Guid? projectId,
        Guid assistantId,
        IReadOnlyCollection<EnvironmentVariableDto>? variables)
    {
        if (!projectId.HasValue || projectId.Value == Guid.Empty)
        {
            return;
        }

        var projectExists = await _context.Projects
            .AnyAsync(project => project.Id == projectId.Value && !project.Deleted);
        if (!projectExists)
        {
            throw new InvalidOperationException($"Project '{projectId.Value}' was not found.");
        }

        var existing = await _context.ProjectAssistantEnvironments
            .FirstOrDefaultAsync(environment => environment.ProjectId == projectId.Value && environment.AssistantId == assistantId);

        var serialized = EnvironmentVariableConfigSerializer.SerializeFromClient(
            variables,
            existing?.EnvironmentConfigJson,
            _settingsSecretsOptions.CurrentValue);

        if (serialized is null)
        {
            if (existing is not null)
            {
                _context.ProjectAssistantEnvironments.Remove(existing);
            }

            return;
        }

        if (existing is null)
        {
            _context.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
            {
                ProjectId = projectId.Value,
                AssistantId = assistantId,
                EnvironmentConfigJson = serialized,
                Created = DateTime.UtcNow
            });
            return;
        }

        existing.EnvironmentConfigJson = serialized;
        existing.Updated = DateTime.UtcNow;
    }

    public async Task<GuideDto> CreateGuideAsync(Guid? teamId, CreateGuideDto dto)
    {
        await EnsureGuideManageAccessAsync(teamId);
        await EnsureNameAvailableInScopeAsync(teamId, dto.Name, null);
        await ValidateCrewScopeAsync(teamId, dto.CrewMemberIds);
        var modelParameters = await NormalizeAndValidateModelParametersAsync(
            dto.ModelId,
            dto.Temperature,
            dto.TopP,
            dto.ReasoningEffort,
            dto.SamplingParametersJson);

        // Validate runtime compatibility
        var members = new List<GuideRuntimeValidationMember>
        {
            new("guide", null, dto.Name, dto.ModelId)
        };
        
        if (dto.CrewMemberIds != null && dto.CrewMemberIds.Count > 0)
        {
            var crewAssistants = await _context.Assistants
                .Where(a => dto.CrewMemberIds.Contains(a.Id))
                .ToListAsync();
                
            members.AddRange(crewAssistants.Select(a => new GuideRuntimeValidationMember("assistant", a.Id, a.Name, a.ModelId)));
        }

        var validation = await ValidateRuntimeCompatibilityAsync(teamId, new GuideRuntimeValidationRequest(members));
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(string.Join(" ", validation.Conflicts));
        }

        var mergedFiles = MergeCreateFiles(dto.Files, dto.Skills);
        ValidateToolLimitFields(dto.MaxToolCallsPerTurn);
        ValidateCrewMemberLimitFields(dto.CrewMemberLimits);

        var guide = CreateAssistantEntity(
            AssistantKind.Guide,
            dto.Name,
            dto.Description,
            dto.Instructions,
            dto.HomePageMarkdown, // guides have home pages
            dto.ModelId,
            modelParameters.Temperature,
            modelParameters.TopP,
            modelParameters.ReasoningEffort,
            modelParameters.SamplingParametersJson,
            dto.AvatarImageBytes,
            dto.AvatarContentType,
            dto.ToolIds,
            dto.CustomTools,
            dto.ContextOptions,
            mergedFiles,
            dto.ConversationStarters,
            dto.CrewMemberIds,
            dto.MaxToolCallsPerTurn,
            dto.CrewMemberLimits,
            teamId
        );

        // Set auth config JSON if provided
        if (dto.AuthProviders is { Count: > 0 })
        {
            guide.AuthConfigJson = SerializeAuthProviders(dto.AuthProviders);
        }

        await ValidateSandboxWireApiConfigAsync(guide.Id, dto.SandboxWireApiConfig);
        guide.SandboxWireApiConfigJson = SerializeSandboxWireApiConfig(dto.SandboxWireApiConfig);
        _context.Assistants.Add(guide);
        if (dto.ProjectId.HasValue && dto.ProjectId.Value != Guid.Empty)
        {
            await SaveProjectEnvironmentAsync(dto.ProjectId, guide.Id, dto.EnvironmentVariables);
        }
        else
        {
            // Global (no-project) editor: EnvironmentVariables targets the guide default environment.
            guide.DefaultEnvironmentConfigJson = EnvironmentVariableConfigSerializer.SerializeFromClient(
                dto.EnvironmentVariables,
                guide.DefaultEnvironmentConfigJson,
                _settingsSecretsOptions.CurrentValue);
        }
        await _context.SaveChangesAsync();
        await StageMcpSandboxSetupIfNeededAsync(dto.ProjectId, guide.Id, dto.CustomTools);

        // Create markdown shadows for vector store files
        var vectorStoreFiles = guide.Files.Where(f => f.FolderKind == "VectorStore").ToList();
        foreach (var file in vectorStoreFiles)
        {
            try
            {
                await _markdownExtractionService.CreateAssistantFileMarkdownShadowAsync(file.Id);
                _logger.LogInformation("Created markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                    file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                    file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
                // Don't fail the creation - extraction will be retried
            }
        }

        return new GuideDto(
            guide.Id,
            guide.Name,
            guide.Description ?? string.Empty,
            guide.AvatarImageBytes != null ? $"/api/guides/{guide.Id}/avatar?t={guide.Updated?.Ticks ?? guide.Created.Ticks}" : null,
            guide.ModelId,
            null,
            guide.Tools.Count,
            guide.CrewMembers.Count,
            guide.Created,
            guide.Updated
        );
    }

    public async Task<GuideDto> UpdateGuideAsync(Guid? teamId, Guid guideId, UpdateGuideDto dto)
    {
        await EnsureGuideManageAccessAsync(teamId);
        if (await LoadInScopeAsync(guideId, AssistantKind.Guide, teamId) == null)
        {
            throw new KeyNotFoundException($"Guide {guideId} not found");
        }
        await EnsureNameAvailableInScopeAsync(teamId, dto.Name, guideId);
        await ValidateCrewScopeAsync(teamId, dto.CrewMemberIds);
        var modelParameters = await NormalizeAndValidateModelParametersAsync(
            dto.ModelId,
            dto.Temperature,
            dto.TopP,
            dto.ReasoningEffort,
            dto.SamplingParametersJson);

        // Validate runtime compatibility
        var members = new List<GuideRuntimeValidationMember>
        {
            new("guide", guideId, dto.Name, dto.ModelId)
        };
        
        if (dto.CrewMemberIds != null && dto.CrewMemberIds.Count > 0)
        {
            var crewAssistants = await _context.Assistants
                .Where(a => dto.CrewMemberIds.Contains(a.Id))
                .ToListAsync();
                
            members.AddRange(crewAssistants.Select(a => new GuideRuntimeValidationMember("assistant", a.Id, a.Name, a.ModelId)));
        }

        var validation = await ValidateRuntimeCompatibilityAsync(teamId, new GuideRuntimeValidationRequest(members));
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(string.Join(" ", validation.Conflicts));
        }

        ValidateToolLimitFields(dto.MaxToolCallsPerTurn);
        ValidateCrewMemberLimitFields(dto.CrewMemberLimits);

        var guide = await UpdateAssistantEntityAsync(
            guideId,
            AssistantKind.Guide,
            dto.Name,
            dto.Description,
            dto.Instructions,
            dto.HomePageMarkdown, // guides have home pages
            dto.ModelId,
            modelParameters.Temperature,
            modelParameters.TopP,
            modelParameters.ReasoningEffort,
            modelParameters.SamplingParametersJson,
            dto.AvatarImageBytes,
            dto.AvatarContentType,
            dto.ToolIds,
            dto.CustomTools,
            dto.ContextOptions,
            dto.FileIdsToKeep,
            MergeUpdateFiles(dto.FilesToAdd, dto.Skills),
            dto.Skills,
            dto.ConversationStarters,
            dto.CrewMemberIds,
            dto.MaxToolCallsPerTurn,
            dto.CrewMemberLimits,
            teamId
        );

        // Update auth config JSON
        guide.AuthConfigJson = dto.AuthProviders is { Count: > 0 }
            ? SerializeAuthProviders(dto.AuthProviders)
            : null;
        await ValidateSandboxWireApiConfigAsync(guideId, dto.SandboxWireApiConfig);
        guide.SandboxWireApiConfigJson = SerializeSandboxWireApiConfig(dto.SandboxWireApiConfig);
        if (dto.ProjectId.HasValue && dto.ProjectId.Value != Guid.Empty)
        {
            await SaveProjectEnvironmentAsync(dto.ProjectId, guide.Id, dto.EnvironmentVariables);
        }
        else
        {
            // Global (no-project) editor: EnvironmentVariables targets the guide default environment.
            guide.DefaultEnvironmentConfigJson = EnvironmentVariableConfigSerializer.SerializeFromClient(
                dto.EnvironmentVariables,
                guide.DefaultEnvironmentConfigJson,
                _settingsSecretsOptions.CurrentValue);
        }
        await _context.SaveChangesAsync();
        await StageMcpSandboxSetupIfNeededAsync(dto.ProjectId, guide.Id, dto.CustomTools);

        AssistantDefinitionCacheInvalidator.Invalidate(guide.Name, teamId);

        return new GuideDto(
            guide.Id,
            guide.Name,
            guide.Description ?? string.Empty,
            guide.AvatarImageBytes != null ? $"/api/guides/{guide.Id}/avatar?t={guide.Updated?.Ticks ?? guide.Created.Ticks}" : null,
            guide.ModelId,
            null,
            guide.Tools.Count,
            guide.CrewMembers.Count,
            guide.Created,
            guide.Updated
        );
    }

    public async Task<bool> DeleteGuideAsync(Guid? teamId, Guid guideId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var guide = await LoadInScopeAsync(guideId, AssistantKind.Guide, teamId);
        if (guide == null)
            return false;

        var guideName = guide.Name;

        _context.Assistants.Remove(guide); // Cascade will handle guide-assistant relationships
        await _context.SaveChangesAsync();

        // Invalidate caches to ensure deleted guide is no longer accessible
        AssistantDefinitionCacheInvalidator.Invalidate(guideName, teamId);

        return true;
    }

    public async Task<GuideDto> DuplicateGuideAsync(Guid? teamId, Guid guideId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var source = await LoadInScopeAsync(guideId, AssistantKind.Guide, teamId)
            ?? throw new KeyNotFoundException($"Guide {guideId} not found");
        var copy = await DuplicateAssistantEntityAsync(source, teamId);
        return new GuideDto(
            copy.Id, copy.Name, copy.Description ?? string.Empty,
            copy.AvatarImageBytes != null ? $"/api/guides/{copy.Id}/avatar" : null,
            copy.ModelId, null, copy.Tools.Count, copy.CrewMembers.Count, copy.Created, copy.Updated);
    }

    public async Task<byte[]?> GetGuideAvatarBytesAsync(Guid? teamId, Guid guideId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var guide = await LoadInScopeAsync(guideId, AssistantKind.Guide, teamId);
        return guide?.AvatarImageBytes;
    }

    public async Task<IEnumerable<GuideDto>> GetMergedGuidesAsync(Guid teamId, Guid? projectId = null)
    {
        // R2 + R6: global UNION team, Owner-only; non-owners 404 via the guard.
        await EnsureGuideManageAccessAsync(teamId);
        var hiddenGuideIds = await _systemGuideCatalogFilter.GetHiddenGuideIdsForCatalogAsync(projectId);

        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Guide && !hiddenGuideIds.Contains(a.Id)
                && (a.OwnerTeamId == null || a.OwnerTeamId == teamId))
            .OrderBy(a => a.Created)
            .Select(a => new GuideDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/guides/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.CrewMembers.Select(ga => ga.AssistantId).Distinct().Count(),
                a.Created,
                a.Updated
            )
            {
                OwnerTeamId = a.OwnerTeamId
            })
            .ToListAsync();
    }

    // Projection helpers for the copy-on-edit redirect paths (R3): build the list-shaped
    // DTO from an already-loaded team-owned entity, tagged with its owning team.
    private static GuideDto ProjectGuideToDto(Assistant a) => new GuideDto(
        a.Id,
        a.Name,
        a.Description ?? string.Empty,
        a.AvatarImageBytes != null ? $"/api/guides/{a.Id}/avatar" : null,
        a.ModelId,
        null,
        a.Tools.Count,
        a.CrewMembers.Count,
        a.Created,
        a.Updated)
    {
        OwnerTeamId = a.OwnerTeamId
    };

    private static AssistantDto ProjectAssistantToDto(Assistant a) => new AssistantDto(
        a.Id,
        a.Name,
        a.Description ?? string.Empty,
        a.AvatarImageBytes != null ? $"/api/assistants/{a.Id}/avatar" : null,
        a.ModelId,
        null,
        a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
        [.. a.GuideMemberships.Select(ga => ga.Guide.Name)],
        a.Created,
        a.Updated)
    {
        OwnerTeamId = a.OwnerTeamId
    };

    public async Task<GuideDto> CopyGlobalGuideToTeamAsync(Guid teamId, Guid guideId)
    {
        // R3: copy-on-edit. The source must be a GLOBAL row (OwnerTeamId null); the global
        // row is never written. Same name in team scope; collision -> 409 semantics.
        await EnsureGuideManageAccessAsync(teamId);
        var source = await _context.Assistants
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == guideId && a.Kind == AssistantKind.Guide && a.OwnerTeamId == null);
        if (source == null)
        {
            // Already copied (or the id was never global): a team-owned row with this id is
            // the natural target - hand it back so the client's save lands on the copy
            // instead of dead-ending. Otherwise the row is missing/foreign -> 404.
            var teamRow = await _context.Assistants
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == guideId && a.Kind == AssistantKind.Guide && a.OwnerTeamId == teamId);
            if (teamRow != null)
            {
                return ProjectGuideToDto(teamRow);
            }
            throw new KeyNotFoundException($"Global guide {guideId} not found");
        }
        var existingTeamCopy = await _context.Assistants
            .AsNoTracking()
            .FirstOrDefaultAsync(a =>
                a.Kind == AssistantKind.Guide
                && a.OwnerTeamId == teamId
                && a.Name.ToLower() == source.Name.ToLower());
        if (existingTeamCopy != null)
        {
            // A team copy already carries the name: redirect the save onto it rather than
            // 409. The copy is the intended target of copy-on-edit; the global row stays
            // untouched either way.
            return ProjectGuideToDto(existingTeamCopy);
        }
        var copy = await DuplicateAssistantEntityWithCrewRemapAsync(source, teamId, source.Name);
        return new GuideDto(
            copy.Id, copy.Name, copy.Description ?? string.Empty,
            copy.AvatarImageBytes != null ? $"/api/guides/{copy.Id}/avatar" : null,
            copy.ModelId, null, copy.Tools.Count, copy.CrewMembers.Count, copy.Created, copy.Updated)
        {
            OwnerTeamId = teamId
        };
    }

    /// <summary>
    /// Deep copy of a global entity into the team (R3): tools, context options, conversation
    /// starters, files, OpenAPI schemas+operations, skill metas, auth config, sampling params,
    /// avatar, default env config, sandbox wire config and metadata; same name; crew remapped -
    /// global crew copied recursively, team-owned crew reused, foreign-team crew skipped.
    /// </summary>
    private async Task<Assistant> DuplicateAssistantEntityWithCrewRemapAsync(Assistant source, Guid teamId, string copyName)
    {
        var copy = new Assistant
        {
            Id = Guid.NewGuid(),
            Kind = source.Kind,
            OwnerTeamId = teamId,
            Name = copyName,
            Description = source.Description,
            Instructions = source.Instructions,
            HomePageMarkdown = source.HomePageMarkdown,
            ModelId = source.ModelId,
            Temperature = source.Temperature,
            TopP = source.TopP,
            ReasoningEffort = source.ReasoningEffort,
            SamplingParametersJson = source.SamplingParametersJson,
            MaxToolCallsPerTurn = source.MaxToolCallsPerTurn,
            AvatarImageBytes = source.AvatarImageBytes,
            AvatarContentType = source.AvatarContentType,
            AuthConfigJson = source.AuthConfigJson,
            SandboxWireApiConfigJson = source.SandboxWireApiConfigJson,
            DefaultEnvironmentConfigJson = source.DefaultEnvironmentConfigJson,
            IsActive = true,
            Created = DateTime.UtcNow
        };

        _context.Assistants.Add(copy);
        await _context.SaveChangesAsync();

        var sourceTools = await _context.AssistantTools
            .Where(t => t.AssistantId == source.Id).ToListAsync();
        foreach (var tool in sourceTools)
        {
            _context.AssistantTools.Add(new AssistantTool
            {
                AssistantId = copy.Id,
                ToolId = tool.ToolId,
                Created = DateTime.UtcNow
            });
        }

        var sourceContextOptions = await _context.AssistantContextOptions
            .Where(c => c.AssistantId == source.Id).ToListAsync();
        foreach (var option in sourceContextOptions)
        {
            _context.AssistantContextOptions.Add(new AssistantContextOption
            {
                AssistantId = copy.Id,
                Key = option.Key,
                Value = option.Value,
                Created = DateTime.UtcNow
            });
        }

        var sourceStarters = await _context.AssistantConversationStarters
            .Where(c => c.AssistantId == source.Id).ToListAsync();
        foreach (var starter in sourceStarters)
        {
            _context.AssistantConversationStarters.Add(new AssistantConversationStarter
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                Prompt = starter.Prompt,
                OrderIndex = starter.OrderIndex,
                Created = DateTime.UtcNow
            });
        }

        var sourceFiles = await _context.AssistantFiles
            .Where(f => f.AssistantId == source.Id).ToListAsync();
        foreach (var file in sourceFiles)
        {
            _context.AssistantFiles.Add(new AssistantFile
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                FolderKind = file.FolderKind,
                VectorStoreName = file.VectorStoreName,
                RelativePath = file.RelativePath,
                ContentBytes = file.ContentBytes,
                ContentType = file.ContentType,
                Created = DateTime.UtcNow
            });
        }

        var sourceSchemas = await _context.AssistantOpenApiSchemas
            .Include(s => s.AuthProvider)
            .Where(s => s.AssistantId == source.Id).ToListAsync();
        foreach (var schema in sourceSchemas)
        {
            AssistantAuthProvider? newAuthProvider = null;
            if (schema.AuthProvider != null)
            {
                var sourceAuth = schema.AuthProvider;
                newAuthProvider = new AssistantAuthProvider
                {
                    Id = Guid.NewGuid(),
                    ProviderId = sourceAuth.ProviderId,
                    AuthType = sourceAuth.AuthType,
                    ClientId = sourceAuth.ClientId,
                    Tenant = sourceAuth.Tenant,
                    HeaderName = sourceAuth.HeaderName,
                    ValueTemplate = sourceAuth.ValueTemplate,
                    UserConfigPolicy = sourceAuth.UserConfigPolicy,
                    Created = DateTime.UtcNow
                };
                var sourceScopes = await _context.AssistantAuthScopes
                    .Where(sc => sc.AssistantAuthProviderId == sourceAuth.Id).ToListAsync();
                foreach (var scope in sourceScopes)
                {
                    newAuthProvider.Scopes.Add(new AssistantAuthScope
                    {
                        AssistantAuthProviderId = newAuthProvider.Id,
                        Scope = scope.Scope,
                        Created = DateTime.UtcNow
                    });
                }
                _context.AssistantAuthProviders.Add(newAuthProvider);
            }

            var newSchema = new AssistantOpenApiSchema
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                Name = schema.Name,
                SpecificationJson = schema.SpecificationJson,
                ApiHost = schema.ApiHost,
                AuthProviderId = newAuthProvider?.Id,
                Created = DateTime.UtcNow
            };
            _context.AssistantOpenApiSchemas.Add(newSchema);

            var sourceOperations = await _context.AssistantOpenApiOperations
                .Where(op => op.SchemaId == schema.Id).ToListAsync();
            foreach (var operation in sourceOperations)
            {
                _context.AssistantOpenApiOperations.Add(new AssistantOpenApiOperation
                {
                    Id = Guid.NewGuid(),
                    SchemaId = newSchema.Id,
                    OperationId = operation.OperationId,
                    Method = operation.Method,
                    Path = operation.Path,
                    Summary = operation.Summary,
                    SchemaFragmentJson = operation.SchemaFragmentJson,
                    ToolDefinitionJson = operation.ToolDefinitionJson,
                    Created = DateTime.UtcNow
                });
            }
        }

        var sourceSkillMetas = await _context.AssistantSkillMetas
            .Where(s => s.AssistantId == source.Id).ToListAsync();
        foreach (var meta in sourceSkillMetas)
        {
            _context.AssistantSkillMetas.Add(new AssistantSkillMeta
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                SkillName = meta.SkillName,
                Description = meta.Description,
                Enabled = meta.Enabled,
                DisplayOrder = meta.DisplayOrder,
                SkillId = meta.SkillId,
                CatalogVersion = meta.CatalogVersion,
                ContentHash = meta.ContentHash,
                Created = DateTime.UtcNow
            });
        }

        // Crew remap (R3): global crew members are copied into the team (recursively for
        // guides); team-owned crew are reused; foreign-team crew are skipped with a warning.
        var sourceCrew = await _context.GuideMembers
            .Where(m => m.GuideId == source.Id)
            .OrderBy(m => m.DisplayOrder ?? int.MaxValue)
            .ToListAsync();
        var crewIds = sourceCrew.Select(m => m.AssistantId).Distinct().ToList();
        var crewRows = await _context.Assistants
            .AsNoTracking()
            .Where(a => crewIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Name, a.OwnerTeamId, a.Kind })
            .ToListAsync();

        var crewByTeamName = new Dictionary<(Guid, string), Guid>();

        foreach (var member in sourceCrew)
        {
            var crew = crewRows.FirstOrDefault(o => o.Id == member.AssistantId);
            if (crew == null)
            {
                _logger.LogWarning("Copy-on-edit: crew member {AssistantId} of guide {GuideId} vanished; skipped.", member.AssistantId, source.Id);
                continue;
            }

            Guid resolvedAssistantId;
            if (crew.OwnerTeamId == teamId)
            {
                resolvedAssistantId = member.AssistantId;
            }
            else if (crew.OwnerTeamId != null)
            {
                _logger.LogWarning("Copy-on-edit: skipping foreign-team crew member {AssistantId} of guide {GuideId}.", member.AssistantId, source.Id);
                continue;
            }
            else if (crew.Kind == AssistantKind.Guide)
            {
                var key = (teamId, crew.Name);
                if (crewByTeamName.TryGetValue(key, out var remapped))
                {
                    resolvedAssistantId = remapped;
                }
                else
                {
                    var existing = await _context.Assistants.AsNoTracking().FirstOrDefaultAsync(a =>
                        a.OwnerTeamId == teamId && a.Name == crew.Name);
                    if (existing != null)
                    {
                        resolvedAssistantId = existing.Id;
                    }
                    else
                    {
                        var globalCrew = await _context.Assistants.AsNoTracking()
                            .FirstOrDefaultAsync(a => a.Id == member.AssistantId);
                        resolvedAssistantId = globalCrew == null
                            ? member.AssistantId
                            : (await DuplicateAssistantEntityWithCrewRemapAsync(globalCrew, teamId, globalCrew.Name)).Id;
                    }
                    crewByTeamName[key] = resolvedAssistantId;
                }
            }
            else
            {
                // Global assistant (non-guide crew): reuse by team-scope name, else copy.
                var existing = await _context.Assistants.AsNoTracking().FirstOrDefaultAsync(a =>
                    a.OwnerTeamId == teamId && a.Name == crew.Name);
                if (existing != null)
                {
                    resolvedAssistantId = existing.Id;
                }
                else
                {
                    var globalCrew = await _context.Assistants.AsNoTracking()
                        .FirstOrDefaultAsync(a => a.Id == member.AssistantId);
                    resolvedAssistantId = globalCrew == null
                        ? member.AssistantId
                        : (await DuplicateAssistantEntityWithCrewRemapAsync(globalCrew, teamId, globalCrew.Name)).Id;
                }
            }

            _context.GuideMembers.Add(new GuideMember
            {
                GuideId = copy.Id,
                AssistantId = resolvedAssistantId,
                DisplayOrder = member.DisplayOrder,
                MaxToolCallsPerInvocation = member.MaxToolCallsPerInvocation,
                ExcludeCurrentTurnToolContext = member.ExcludeCurrentTurnToolContext,
                Created = DateTime.UtcNow
            });
        }

        await _context.SaveChangesAsync();

        AssistantDefinitionCacheInvalidator.Invalidate(copy.Name, teamId);
        return copy;
    }

    #endregion

    #region Assistants

    public async Task<IEnumerable<AssistantDto>> GetAssistantsAsync(Guid? teamId = null)
    {
        await EnsureGuideManageAccessAsync(teamId);
        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Assistant
                && (teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value))
            .OrderBy(a => a.Name)
            .Select(a => new AssistantDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/assistants/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.GuideMemberships.Select(ga => ga.Guide.Name).ToList(),
                a.Created,
                a.Updated
            ))
            .ToListAsync();
    }

    public async Task<AssistantDetailsDto?> GetAssistantAsync(Guid? teamId, Guid assistantId, Guid? projectId = null)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var assistant = await _context.Assistants
            .Include(a => a.Model)
            .Include(a => a.Tools).ThenInclude(t => t.Tool)
            .Include(a => a.ContextOptions)
            .Include(a => a.OpenApiSchemas).ThenInclude(s => s.AuthProvider).ThenInclude(ap => ap!.Scopes)
            .Include(a => a.OpenApiSchemas).ThenInclude(s => s.Operations)
            .Include(a => a.Files)
            .Include(a => a.SkillMetas)
            .Include(a => a.ConversationStarters)
            .Include(a => a.GuideMemberships).ThenInclude(ga => ga.Guide)
            // Team context also READS global rows (R2/R3); writes stay team-scoped.
            .Where(a => a.Id == assistantId && a.Kind == AssistantKind.Assistant
                && (teamId == null ? a.OwnerTeamId == null
                    : (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null)))
            .FirstOrDefaultAsync();

        if (assistant == null)
            return null;

        var assistantDto = new AssistantDto(
            assistant.Id,
            assistant.Name,
            assistant.Description ?? string.Empty,
            assistant.AvatarImageBytes != null ? $"/api/assistants/{assistant.Id}/avatar" : null,
            assistant.ModelId,
            assistant.Model?.DisplayName,
            assistant.Tools.Count + assistant.OpenApiSchemas.Sum(s => s.Operations.Count),
            [.. assistant.GuideMemberships.Select(ga => ga.Guide.Name)],
            assistant.Created,
            assistant.Updated
        )
        {
            // See GetGuideAsync: details must carry the owning scope tag for the
            // client's copy-on-edit gate.
            OwnerTeamId = assistant.OwnerTeamId
        };

        var tools = assistant.Tools.Select(t => new ToolAssignmentDto(
            t.ToolId,
            t.Tool.ToolType,
            t.Tool.DisplayName,
            false
        )).ToList();

        var contextOptions = assistant.ContextOptions.Select(co => new ContextOptionDto(
            co.Key,
            co.Value
        )).ToList();

        // Convert OpenApiSchemas back to CustomToolDto format
        var customTools = assistant.OpenApiSchemas.Select(schema => 
        {
            OpenApiAuthConfigDto? authConfig = null;
            if (schema.AuthProvider != null)
            {
                // Never return the actual ValueTemplate (secret) - mask it if present
                var maskedValue = string.IsNullOrEmpty(schema.AuthProvider.ValueTemplate) 
                    ? null 
                    : "••••••••";
                
                authConfig = new OpenApiAuthConfigDto(
                    schema.AuthProvider.AuthType,
                    schema.AuthProvider.ClientId,
                    schema.AuthProvider.Tenant,
                    [.. schema.AuthProvider.Scopes.Select(s => s.Scope)],
                    maskedValue, // Return masked value for write-only field
                    schema.AuthProvider.HeaderName,
                    schema.AuthProvider.UserConfigPolicy
                );
            }

            var operations = schema.Operations.Select(op => new OpenApiOperationDto(
                op.Id,
                op.OperationId,
                op.Method,
                op.Path,
                op.Summary,
                op.SchemaFragmentJson,
                op.ToolDefinitionJson
            )).ToList();

            return new CustomToolDto(
                schema.Name,
                schema.SpecificationJson,
                schema.ApiHost,
                authConfig,
                operations
            );
        }).ToList();

        // Load non-skill files with markdown shadows
        var files = new List<FileDto>();
        foreach (var f in assistant.Files.Where(file =>
                     !string.Equals(file.FolderKind, "Skill", StringComparison.OrdinalIgnoreCase)))
        {
            AssistantFileMarkdownShadowDto? shadowDto = null;
            if (f.FolderKind == "VectorStore")
            {
                var shadow = await _markdownExtractionService.GetAssistantFileMarkdownShadowAsync(f.Id);
                if (shadow != null)
                {
                    shadowDto = new AssistantFileMarkdownShadowDto(
                        shadow.Id,
                        shadow.OriginalAssistantFileId,
                        shadow.ContentHash,
                        shadow.FileSize,
                        shadow.Status,
                        shadow.ErrorMessage,
                        shadow.Created,
                        shadow.ProcessedAt,
                        shadow.IsIndexed
                    );
                }
            }

            files.Add(new FileDto(
                f.Id,
                f.FolderKind,
                f.VectorStoreName,
                f.RelativePath,
                f.ContentType,
                f.Created,
                shadowDto
            ));
        }

        var catalogVersionsForAssistant = assistant.Kind == AssistantKind.Guide
            ? await CatalogVersionLookup.ResolveForAsync(_context, assistant.SkillMetas)
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var skills = assistant.Kind == AssistantKind.Guide
            ? SkillDtoBuilder.BuildFromAssistantFiles(
                assistant.Files,
                assistant.SkillMetas,
                catalogCurrentVersions: catalogVersionsForAssistant)
            : [];

        if (assistant.Kind == AssistantKind.Assistant)
        {
            foreach (var f in assistant.Files.Where(file =>
                         string.Equals(file.FolderKind, "Skill", StringComparison.OrdinalIgnoreCase)))
            {
                files.Add(new FileDto(
                    f.Id,
                    f.FolderKind,
                    f.VectorStoreName,
                    f.RelativePath,
                    f.ContentType,
                    f.Created,
                    null));
            }
        }

        var conversationStarters = assistant.ConversationStarters
            .OrderBy(cs => cs.OrderIndex)
            .Select(cs => new ConversationStarterDto(
                cs.Id,
                cs.Prompt,
                cs.OrderIndex
            )).ToList();

        var environmentVariables = await GetProjectEnvironmentForClientAsync(projectId, assistant.Id);

        return new AssistantDetailsDto(
            assistantDto,
            assistant.Instructions,
            assistant.Temperature,
            assistant.TopP,
            assistant.ReasoningEffort,
            tools,
            contextOptions,
            customTools,
            files,
            conversationStarters
        )
        {
            EnvironmentVariables = environmentVariables.Count > 0 ? environmentVariables : null,
            DefaultEnvironmentVariables = EnvironmentVariableConfigSerializer.DeserializeForClient(assistant.DefaultEnvironmentConfigJson),
            Skills = skills.Count > 0 ? skills : null,
            MaxToolCallsPerTurn = assistant.MaxToolCallsPerTurn
        };
    }

    public async Task<AssistantDto> CreateAssistantAsync(Guid? teamId, CreateAssistantDto dto)
    {
        await EnsureGuideManageAccessAsync(teamId);
        await EnsureNameAvailableInScopeAsync(teamId, dto.Name, null);
        var modelParameters = await NormalizeAndValidateModelParametersAsync(
            dto.ModelId,
            dto.Temperature,
            dto.TopP,
            dto.ReasoningEffort,
            dto.SamplingParametersJson);

        var mergedFiles = MergeCreateFiles(dto.Files, dto.Skills);
        ValidateToolLimitFields(dto.MaxToolCallsPerTurn);

        var assistant = CreateAssistantEntity(
            AssistantKind.Assistant,
            dto.Name,
            dto.Description,
            dto.Instructions,
            null, // homePageMarkdown - assistants don't have home pages
            dto.ModelId,
            modelParameters.Temperature,
            modelParameters.TopP,
            modelParameters.ReasoningEffort,
            modelParameters.SamplingParametersJson,
            dto.AvatarImageBytes,
            dto.AvatarContentType,
            dto.ToolIds,
            dto.CustomTools,
            dto.ContextOptions,
            mergedFiles,
            dto.ConversationStarters,
            null,
            dto.MaxToolCallsPerTurn,
            null,
            teamId
        );
        _context.Assistants.Add(assistant);
        if (dto.ProjectId.HasValue && dto.ProjectId.Value != Guid.Empty)
        {
            await SaveProjectEnvironmentAsync(dto.ProjectId, assistant.Id, dto.EnvironmentVariables);
        }
        else
        {
            // Global (no-project) editor: EnvironmentVariables targets the guide default environment.
            assistant.DefaultEnvironmentConfigJson = EnvironmentVariableConfigSerializer.SerializeFromClient(
                dto.EnvironmentVariables,
                assistant.DefaultEnvironmentConfigJson,
                _settingsSecretsOptions.CurrentValue);
        }
        await _context.SaveChangesAsync();

        if (dto.Skills is { Count: > 0 })
        {
            await _assistantSkillMetaSync.SyncFromSkillSavesAsync(assistant.Id, dto.Skills);
        }

        // Create markdown shadows for vector store files
        var vectorStoreFiles = assistant.Files.Where(f => f.FolderKind == "VectorStore").ToList();
        foreach (var file in vectorStoreFiles)
        {
            try
            {
                await _markdownExtractionService.CreateAssistantFileMarkdownShadowAsync(file.Id);
                _logger.LogInformation("Created markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                    file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                    file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
                // Don't fail the creation - extraction will be retried
            }
        }

        return new AssistantDto(
            assistant.Id,
            assistant.Name,
            assistant.Description ?? string.Empty,
            assistant.AvatarImageBytes != null ? $"/api/assistants/{assistant.Id}/avatar?t={assistant.Updated?.Ticks ?? assistant.Created.Ticks}" : null,
            assistant.ModelId,
            null,
            assistant.Tools.Count,
            [], // No crew memberships at creation
            assistant.Created,
            assistant.Updated
        );
    }

    public async Task<AssistantDto> UpdateAssistantAsync(Guid? teamId, Guid assistantId, UpdateAssistantDto dto)
    {
        await EnsureGuideManageAccessAsync(teamId);
        if (await LoadInScopeAsync(assistantId, AssistantKind.Assistant, teamId) == null)
        {
            throw new KeyNotFoundException($"Assistant {assistantId} not found");
        }
        await EnsureNameAvailableInScopeAsync(teamId, dto.Name, assistantId);
        var modelParameters = await NormalizeAndValidateModelParametersAsync(
            dto.ModelId,
            dto.Temperature,
            dto.TopP,
            dto.ReasoningEffort,
            dto.SamplingParametersJson);

        // Validate runtime compatibility for all guides this assistant is part of
        var guideMemberships = await _context.GuideMembers
            .Include(gm => gm.Guide)
                .ThenInclude(g => g.CrewMembers)
                    .ThenInclude(cm => cm.Assistant)
            .Where(gm => gm.AssistantId == assistantId)
            .ToListAsync();

        foreach (var membership in guideMemberships)
        {
            var members = new List<GuideRuntimeValidationMember>
            {
                new("guide", membership.GuideId, membership.Guide.Name, membership.Guide.ModelId)
            };

            foreach (var cm in membership.Guide.CrewMembers)
            {
                if (cm.AssistantId == assistantId)
                {
                    members.Add(new GuideRuntimeValidationMember("assistant", assistantId, dto.Name, dto.ModelId));
                }
                else if (cm.Assistant != null)
                {
                    members.Add(new GuideRuntimeValidationMember("assistant", cm.AssistantId, cm.Assistant.Name, cm.Assistant.ModelId));
                }
            }

            var validation = await ValidateRuntimeCompatibilityAsync(teamId, new GuideRuntimeValidationRequest(members));
            if (!validation.IsValid)
            {
                throw new InvalidOperationException($"Cannot update assistant because it would break compatibility in guide '{membership.Guide.Name}': {string.Join(" ", validation.Conflicts)}");
            }
        }

        ValidateToolLimitFields(dto.MaxToolCallsPerTurn);

        var assistant = await UpdateAssistantEntityAsync(
            assistantId,
            AssistantKind.Assistant,
            dto.Name,
            dto.Description,
            dto.Instructions,
            null, // homePageMarkdown - assistants don't have home pages
            dto.ModelId,
            modelParameters.Temperature,
            modelParameters.TopP,
            modelParameters.ReasoningEffort,
            modelParameters.SamplingParametersJson,
            dto.AvatarImageBytes,
            dto.AvatarContentType,
            dto.ToolIds,
            dto.CustomTools,
            dto.ContextOptions,
            dto.FileIdsToKeep,
            MergeUpdateFiles(dto.FilesToAdd, dto.Skills),
            dto.Skills,
            dto.ConversationStarters,
            null,
            dto.MaxToolCallsPerTurn,
            null,
            teamId
        );
        if (dto.ProjectId.HasValue && dto.ProjectId.Value != Guid.Empty)
        {
            await SaveProjectEnvironmentAsync(dto.ProjectId, assistant.Id, dto.EnvironmentVariables);
        }
        else
        {
            // Global (no-project) editor: EnvironmentVariables targets the guide default environment.
            assistant.DefaultEnvironmentConfigJson = EnvironmentVariableConfigSerializer.SerializeFromClient(
                dto.EnvironmentVariables,
                assistant.DefaultEnvironmentConfigJson,
                _settingsSecretsOptions.CurrentValue);
        }
        await _context.SaveChangesAsync();

        return new AssistantDto(
            assistant.Id,
            assistant.Name,
            assistant.Description ?? string.Empty,
            assistant.AvatarImageBytes != null ? $"/api/assistants/{assistant.Id}/avatar?t={assistant.Updated?.Ticks ?? assistant.Created.Ticks}" : null,
            assistant.ModelId,
            null,
            assistant.Tools.Count,
            [.. assistant.GuideMemberships.Select(ga => ga.Guide.Name)],
            assistant.Created,
            assistant.Updated
        );
    }

    public async Task<bool> DeleteAssistantAsync(Guid? teamId, Guid assistantId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var assistant = await LoadInScopeAsync(assistantId, AssistantKind.Assistant, teamId);
        if (assistant == null)
            return false;

        var assistantName = assistant.Name;

        _context.Assistants.Remove(assistant);
        await _context.SaveChangesAsync();

        // Invalidate caches to ensure deleted assistant is no longer accessible
        AssistantDefinitionCacheInvalidator.Invalidate(assistantName, teamId);

        return true;
    }

    public async Task<AssistantDto> DuplicateAssistantAsync(Guid? teamId, Guid assistantId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var source = await LoadInScopeAsync(assistantId, AssistantKind.Assistant, teamId)
            ?? throw new KeyNotFoundException($"Assistant {assistantId} not found");
        var copy = await DuplicateAssistantEntityAsync(source, teamId);
        return new AssistantDto(
            copy.Id, copy.Name, copy.Description ?? string.Empty,
            copy.AvatarImageBytes != null ? $"/api/assistants/{copy.Id}/avatar" : null,
            copy.ModelId, null, copy.Tools.Count, [], copy.Created, copy.Updated);
    }

    public async Task<byte[]?> GetAssistantAvatarBytesAsync(Guid? teamId, Guid assistantId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var assistant = await LoadInScopeAsync(assistantId, AssistantKind.Assistant, teamId);
        return assistant?.AvatarImageBytes;
    }

    public async Task<IEnumerable<AssistantDto>> GetMergedAssistantsAsync(Guid teamId)
    {
        // R2 + R6: global UNION team, Owner-only; non-owners 404 via the guard.
        await EnsureGuideManageAccessAsync(teamId);
        return await _context.Assistants
            .Where(a => a.Kind == AssistantKind.Assistant
                && (a.OwnerTeamId == null || a.OwnerTeamId == teamId))
            .OrderBy(a => a.Name)
            .Select(a => new AssistantDto(
                a.Id,
                a.Name,
                a.Description ?? string.Empty,
                a.AvatarImageBytes != null ? $"/api/assistants/{a.Id}/avatar" : null,
                a.ModelId,
                a.Model != null ? a.Model.DisplayName : null,
                a.Tools.Count + a.OpenApiSchemas.Sum(s => s.Operations.Count),
                a.GuideMemberships.Select(ga => ga.Guide.Name).ToList(),
                a.Created,
                a.Updated
            )
            {
                OwnerTeamId = a.OwnerTeamId
            })
            .ToListAsync();
    }

    public async Task<AssistantDto> CopyGlobalAssistantToTeamAsync(Guid teamId, Guid assistantId)
    {
        // R3: copy-on-edit for assistants. Global source only; one-way; same name or 409.
        await EnsureGuideManageAccessAsync(teamId);
        var source = await _context.Assistants
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == assistantId && a.Kind == AssistantKind.Assistant && a.OwnerTeamId == null);
        if (source == null)
        {
            var teamRow = await _context.Assistants
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == assistantId && a.Kind == AssistantKind.Assistant && a.OwnerTeamId == teamId);
            if (teamRow != null)
            {
                return ProjectAssistantToDto(teamRow);
            }
            throw new KeyNotFoundException($"Global assistant {assistantId} not found");
        }
        var existingTeamCopy = await _context.Assistants
            .AsNoTracking()
            .FirstOrDefaultAsync(a =>
                a.Kind == AssistantKind.Assistant
                && a.OwnerTeamId == teamId
                && a.Name.ToLower() == source.Name.ToLower());
        if (existingTeamCopy != null)
        {
            return ProjectAssistantToDto(existingTeamCopy);
        }
        var copy = await DuplicateAssistantEntityWithCrewRemapAsync(source, teamId, source.Name);
        return new AssistantDto(
            copy.Id, copy.Name, copy.Description ?? string.Empty,
            copy.AvatarImageBytes != null ? $"/api/assistants/{copy.Id}/avatar" : null,
            copy.ModelId, null, copy.Tools.Count, [], copy.Created, copy.Updated)
        {
            OwnerTeamId = teamId
        };
    }

    public async Task<List<EnvironmentVariableDto>> GetGuideEnvironmentAsync(Guid teamId, Guid guideId, Guid? projectId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        return await GetScopedEnvironmentAsync(teamId, guideId, projectId);
    }

    public async Task SaveGuideEnvironmentAsync(
        Guid teamId,
        Guid guideId,
        Guid? projectId,
        IReadOnlyCollection<EnvironmentVariableDto>? variables)
    {
        await EnsureGuideManageAccessAsync(teamId);
        await SaveScopedEnvironmentAsync(teamId, guideId, projectId, variables);
    }

    public async Task<List<EnvironmentVariableDto>> GetAssistantEnvironmentAsync(Guid teamId, Guid assistantId, Guid? projectId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        return await GetScopedEnvironmentAsync(teamId, assistantId, projectId);
    }

    public async Task SaveAssistantEnvironmentAsync(
        Guid teamId,
        Guid assistantId,
        Guid? projectId,
        IReadOnlyCollection<EnvironmentVariableDto>? variables)
    {
        await EnsureGuideManageAccessAsync(teamId);
        await SaveScopedEnvironmentAsync(teamId, assistantId, projectId, variables);
    }

    private async Task<List<EnvironmentVariableDto>> GetScopedEnvironmentAsync(Guid teamId, Guid assistantId, Guid? projectId)
    {
        if (projectId is null)
        {
            var teamJson = await _context.TeamAssistantEnvironments
                .AsNoTracking()
                .Where(environment => environment.TeamId == teamId && environment.AssistantId == assistantId)
                .Select(environment => environment.EnvironmentConfigJson)
                .FirstOrDefaultAsync();
            return EnvironmentVariableConfigSerializer.DeserializeForClient(teamJson);
        }

        var project = await _context.Projects
            .AsNoTracking()
            .Where(project => project.Id == projectId.Value && !project.Deleted && project.TeamId == teamId)
            .Select(project => project.Id)
            .FirstOrDefaultAsync();
        if (project == default)
        {
            throw new NotFoundException($"Project '{projectId.Value}' was not found in team '{teamId}'.");
        }

        var projectJson = await _context.ProjectAssistantEnvironments
            .AsNoTracking()
            .Where(environment => environment.ProjectId == projectId.Value && environment.AssistantId == assistantId)
            .Select(environment => environment.EnvironmentConfigJson)
            .FirstOrDefaultAsync();
        return EnvironmentVariableConfigSerializer.DeserializeForClient(projectJson);
    }

    private async Task SaveScopedEnvironmentAsync(
        Guid teamId,
        Guid assistantId,
        Guid? projectId,
        IReadOnlyCollection<EnvironmentVariableDto>? variables)
    {
        // Global rows are never environment-written from a team context (R3): the client
        // copies first, so only team-owned rows are valid targets here.
        var exists = await _context.Assistants
            .AsNoTracking()
            .AnyAsync(a => a.Id == assistantId && a.OwnerTeamId == teamId);
        if (!exists)
        {
            throw new KeyNotFoundException($"Assistant {assistantId} not found in team {teamId}.");
        }

        if (projectId is null)
        {
            // Team scope: exactly the team-Owner gate already applied by the caller path.
            var existing = await _context.TeamAssistantEnvironments
                .FirstOrDefaultAsync(environment => environment.TeamId == teamId && environment.AssistantId == assistantId);
            var serialized = EnvironmentVariableConfigSerializer.SerializeFromClient(
                variables,
                existing?.EnvironmentConfigJson,
                _settingsSecretsOptions.CurrentValue);

            if (serialized is null)
            {
                if (existing is not null)
                {
                    _context.TeamAssistantEnvironments.Remove(existing);
                }
                await _context.SaveChangesAsync();
                return;
            }

            if (existing is null)
            {
                _context.TeamAssistantEnvironments.Add(new TeamAssistantEnvironment
                {
                    TeamId = teamId,
                    AssistantId = assistantId,
                    EnvironmentConfigJson = serialized,
                    Created = DateTime.UtcNow
                });
            }
            else
            {
                existing.EnvironmentConfigJson = serialized;
                existing.Updated = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();
            return;
        }

        // Project override scope: the project must belong to this team; access beyond the
        // team-Owner guard is the project surface's own concern (single-gate rule, plan 3.3).
        var projectExists = await _context.Projects
            .AnyAsync(project => project.Id == projectId.Value && !project.Deleted && project.TeamId == teamId);
        if (!projectExists)
        {
            throw new NotFoundException($"Project '{projectId.Value}' was not found in team '{teamId}'.");
        }

        var existingProject = await _context.ProjectAssistantEnvironments
            .FirstOrDefaultAsync(environment => environment.ProjectId == projectId.Value && environment.AssistantId == assistantId);
        var projectSerialized = EnvironmentVariableConfigSerializer.SerializeFromClient(
            variables,
            existingProject?.EnvironmentConfigJson,
            _settingsSecretsOptions.CurrentValue);

        if (projectSerialized is null)
        {
            if (existingProject is not null)
            {
                _context.ProjectAssistantEnvironments.Remove(existingProject);
            }
            await _context.SaveChangesAsync();
            return;
        }

        if (existingProject is null)
        {
            _context.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
            {
                ProjectId = projectId.Value,
                AssistantId = assistantId,
                EnvironmentConfigJson = projectSerialized,
                Created = DateTime.UtcNow
            });
        }
        else
        {
            existingProject.EnvironmentConfigJson = projectSerialized;
            existingProject.Updated = DateTime.UtcNow;
        }

        await _context.SaveChangesAsync();
    }

    #endregion

    #region OpenAPI Operations

    public async Task<OpenApiOperationDto?> GetOperationAsync(Guid? teamId, Guid operationId)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var operation = await _context.AssistantOpenApiOperations
            .Include(o => o.Schema)
            .ThenInclude(s => s.Assistant)
            .Where(o => o.Id == operationId)
            .FirstOrDefaultAsync();

        if (operation == null)
            return null;

        return new OpenApiOperationDto(
            operation.Id,
            operation.OperationId,
            operation.Method,
            operation.Path,
            operation.Summary,
            operation.SchemaFragmentJson,
            operation.ToolDefinitionJson
        );
    }

    public async Task<OpenApiOperationDto> UpdateOperationAsync(Guid? teamId, Guid operationId, UpdateOperationDto dto)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var operation = await _context.AssistantOpenApiOperations
            .Include(o => o.Schema)
            .ThenInclude(s => s.Assistant)
            .Where(o => o.Id == operationId)
            .FirstOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Operation {operationId} not found");

        // Parse the schema fragment to extract metadata and regenerate tool definition
        try
        {
            var fragment = JsonDocument.Parse(dto.SchemaFragmentJson);
            var root = fragment.RootElement;

            // Extract path, method, and operation details
            var path = root.GetProperty("path").GetString() ?? operation.Path;
            var method = root.GetProperty("method").GetString()?.ToUpper() ?? operation.Method;
            var operationElement = root.GetProperty("operation");

            // Extract summary
            var summary = operationElement.TryGetProperty("summary", out var summaryEl)
                ? summaryEl.GetString()
                : operationElement.TryGetProperty("description", out var descEl)
                ? descEl.GetString()
                : operation.Summary;

            // Build OpenAPI spec using the parent schema server URL (not a hardcoded placeholder)
            var tempSpecJson = ToolSourceValidator.BuildSingleOperationOpenApiSpec(
                operation.Schema.SpecificationJson,
                path,
                method,
                operationElement);
            var toolDefinitions = OpenApiHelper.GetToolDefinitionsFromJson(tempSpecJson);

            var toolDef = toolDefinitions.FirstOrDefault() ?? throw new InvalidOperationException("Failed to generate tool definition from schema fragment");
            var toolDefJson = JsonSerializer.Serialize(toolDef);

            // Update the operation
            operation.Path = path;
            operation.Method = method;
            operation.Summary = summary;
            operation.SchemaFragmentJson = dto.SchemaFragmentJson;
            operation.ToolDefinitionJson = toolDefJson;
            operation.Updated = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            return new OpenApiOperationDto(
                operation.Id,
                operation.OperationId,
                operation.Method,
                operation.Path,
                operation.Summary,
                operation.SchemaFragmentJson,
                operation.ToolDefinitionJson
            );
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to update operation: {ex.Message}", ex);
        }
    }

    public async Task<ToolDefinitionPreviewResultDto> PreviewToolDefinitionAsync(Guid? teamId, PreviewToolDefinitionDto dto)
    {
        // The global group's RequireAdmin policy gates the global path; the
        // team path is guarded here by the team-Owner check. Awaited, never
        // blocked: the preview itself is synchronous (ToolSourceValidator).
        if (teamId != null)
        {
            await EnsureGuideManageAccessAsync(teamId);
        }

        try
        {
            var result = ToolSourceValidator.PreviewOperation(dto.SchemaFragmentJson, dto.OpenApiSpecJson);
            return result;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"Failed to preview tool definition: {ex.Message}", ex);
        }
    }

    #endregion

    #region Validation

    public async Task<GuideRuntimeValidationDto> ValidateRuntimeCompatibilityAsync(Guid? teamId, GuideRuntimeValidationRequest request)
    {
        await EnsureGuideManageAccessAsync(teamId);
        var result = new GuideRuntimeValidationDto(
            IsValid: true,
            Profiles: new List<string>(),
            Conflicts: new List<string>(),
            Warnings: new List<string>()
        );

        if (request.Members == null || request.Members.Count == 0)
        {
            return result;
        }

        var modelIds = request.Members
            .Where(m => !string.IsNullOrEmpty(m.ModelId))
            .Select(m => m.ModelId!)
            .Distinct()
            .ToList();

        if (modelIds.Count == 0)
        {
            return result;
        }

        var models = await _context.Models
            .Where(m => modelIds.Contains(m.ModelId))
            .ToListAsync();

        var localModels = models.Where(m => m.Provider == "llama-cpp").ToList();
        if (localModels.Count == 0)
        {
            return result;
        }

        foreach (var model in localModels)
        {
            if (!ModelChatBehavior.HasConfiguredBehavior(model))
            {
                result.Warnings.Add($"Model {model.DisplayName} is missing model-owned chat behavior configuration.");
                continue;
            }

            if (!result.Profiles.Contains(model.ModelId, StringComparer.OrdinalIgnoreCase))
            {
                result.Profiles.Add(model.ModelId);
            }
        }

        return result;
    }

    #endregion

    #region Helper Methods

    private async Task<NormalizedModelParameters> NormalizeAndValidateModelParametersAsync(
        string? modelId,
        float? temperature,
        double? topP,
        string? reasoningEffort,
        string? samplingParametersJson = null)
    {
        Dictionary<string, double>? samplingOverrides = null;
        if (!string.IsNullOrWhiteSpace(samplingParametersJson))
        {
            try
            {
                samplingOverrides = JsonSerializer.Deserialize<Dictionary<string, double>>(
                    samplingParametersJson, JsonCaseInsensitiveOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    "SamplingParametersJson must be a valid JSON object mapping parameter names to numeric values.", ex);
            }
        }

        var hasAnyParameter = temperature.HasValue || topP.HasValue
            || !string.IsNullOrWhiteSpace(reasoningEffort)
            || samplingOverrides is { Count: > 0 };
        if (!hasAnyParameter)
        {
            return NormalizedModelParameters.Empty;
        }

        if (string.IsNullOrWhiteSpace(modelId))
        {
            if (!string.IsNullOrWhiteSpace(reasoningEffort))
            {
                throw new InvalidOperationException("ModelId is required when reasoningEffort is specified.");
            }

            return NormalizedModelParameters.Empty;
        }

        var model = await _context.Models
            .AsNoTracking()
            .Where(m => m.ModelId == modelId)
            .SingleOrDefaultAsync();

        if (model == null)
        {
            throw new InvalidOperationException($"Model '{modelId}' was not found.");
        }

        if (string.Equals(model.Provider, "llama-cpp", StringComparison.OrdinalIgnoreCase))
        {
            LocalRuntimeConfigurationParser.ParseRequired(model.ModelId, model.RuntimeConfigJson);
            var profile = ModelChatBehavior.ToRuntimeProfileData(model);

            ValidateSamplingParameters(model.ModelId, profile, temperature, topP, samplingOverrides);

            if (!string.IsNullOrWhiteSpace(reasoningEffort))
            {
                ValidateReasoningEffortChoice(model.ModelId, model.ReasoningChoicesJson, profile, reasoningEffort);
            }

            return new NormalizedModelParameters(
                temperature,
                topP,
                NormalizeReasoningEffort(reasoningEffort),
                string.IsNullOrWhiteSpace(samplingParametersJson) ? null : samplingParametersJson);
        }

        float? normalizedTemperature = temperature;
        double? normalizedTopP = topP;
        string? normalizedSamplingParametersJson =
            string.IsNullOrWhiteSpace(samplingParametersJson) ? null : samplingParametersJson;

        if (ModelChatBehavior.HasRowOwnedSamplingSurface(model))
        {
            var profile = ModelChatBehavior.ToRowOwnedSamplingProfile(model);
            ValidateSamplingParameters(model.ModelId, profile, temperature, topP, samplingOverrides);
        }
        else
        {
            // Empty/missing row surface: guide rows must not keep sampling values they cannot declare.
            normalizedTemperature = null;
            normalizedTopP = null;
            normalizedSamplingParametersJson = null;
        }

        if (!string.IsNullOrWhiteSpace(reasoningEffort))
        {
            ValidateCatalogReasoningEffortChoice(model.ModelId, model.ReasoningChoicesJson, reasoningEffort);
        }

        return new NormalizedModelParameters(
            normalizedTemperature,
            normalizedTopP,
            NormalizeReasoningEffort(reasoningEffort),
            normalizedSamplingParametersJson);
    }

    private static string? NormalizeReasoningEffort(string? reasoningEffort)
    {
        if (string.IsNullOrWhiteSpace(reasoningEffort))
        {
            return null;
        }

        // Preserve "none" as a first-class value: catalog models that declare it use it to
        // DISABLE thinking (their ThinkingControlJson has a "none" action entry), and the
        // entity editor must round-trip it. Collapsing it to null here made the editor snap
        // the selection back to the model's defaultChoice after every save, and made a saved
        // "None" indistinguishable from "unspecified" at runtime. Null now means
        // "unspecified" only (the model row's defaultChoice applies).
        return reasoningEffort.Trim();
    }

    private sealed record NormalizedModelParameters(
        float? Temperature,
        double? TopP,
        string? ReasoningEffort,
        string? SamplingParametersJson)
    {
        public static NormalizedModelParameters Empty { get; } = new(null, null, null, null);
    }

    private static void ValidateSamplingParameters(
        string modelId,
        RuntimeProfileData profile,
        float? temperature,
        double? topP,
        Dictionary<string, double>? samplingOverrides = null)
    {
        if (temperature.HasValue)
        {
            ValidateParameterRange(modelId, profile, "temperature", temperature.Value);
        }

        if (topP.HasValue)
        {
            ValidateParameterRange(modelId, profile, "top_p", topP.Value);
        }

        if (samplingOverrides is { Count: > 0 })
        {
            foreach (var (key, value) in samplingOverrides)
            {
                ValidateParameterRange(modelId, profile, key, value);
            }
        }
    }

    private static void ValidateParameterRange(string modelId, RuntimeProfileData profile, string key, double value)
    {
        if (!profile.SamplingParameters.TryGetValue(key, out var definition))
        {
            throw new InvalidOperationException(
                $"Parameter '{key}' is not supported by model '{modelId}'.");
        }

        if (value < definition.Min || value > definition.Max)
        {
            throw new InvalidOperationException(
                $"Parameter '{key}' value {value} is out of range for model '{modelId}'. Valid range: {definition.Min} to {definition.Max}.");
        }
    }

    private static void ValidateReasoningEffortChoice(
        string modelId,
        string? reasoningChoicesJson,
        RuntimeProfileData profile,
        string reasoningEffort)
    {
        var profileChoices = profile.ThinkingControl.ChoiceActions?.Keys.ToList() ?? [];
        var modelChoices = ParseReasoningChoices(reasoningChoicesJson);

        var validChoices = modelChoices.Count > 0
            ? profileChoices.Where(c => modelChoices.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList()
            : profileChoices;

        if (validChoices.Count == 0)
        {
            throw new InvalidOperationException(
                $"Model '{modelId}' does not support reasoningEffort.");
        }

        if (!validChoices.Any(c => string.Equals(c, reasoningEffort, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Reasoning effort '{reasoningEffort}' is invalid for model '{modelId}'. Valid values: {string.Join(", ", validChoices)}");
        }
    }

    private static List<string> ParseReasoningChoices(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonCaseInsensitiveOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void ValidateCatalogReasoningEffortChoice(string modelId, string? reasoningChoicesJson, string reasoningEffort)
    {
        if (string.IsNullOrWhiteSpace(reasoningChoicesJson))
        {
            throw new InvalidOperationException(
                $"Model '{modelId}' does not define reasoning choices. Configure ReasoningChoicesJson in the model catalog.");
        }

        List<string>? choices;
        try
        {
            choices = JsonSerializer.Deserialize<List<string>>(reasoningChoicesJson, JsonCaseInsensitiveOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"Model '{modelId}' has invalid ReasoningChoicesJson. Expected a JSON array of strings.", ex);
        }

        if (choices == null || choices.Count == 0)
        {
            throw new InvalidOperationException(
                $"Model '{modelId}' has no reasoning choices configured.");
        }

        if (!choices.Any(choice => string.Equals(choice, reasoningEffort, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Reasoning effort '{reasoningEffort}' is invalid for model '{modelId}'. Valid values: {string.Join(", ", choices)}");
        }
    }

    /// <summary>
    /// Core logic for creating an assistant or guide entity. Handles all shared logic.
    /// </summary>
    private static void ValidateToolLimitFields(int? maxToolCallsPerTurn)
    {
        if (maxToolCallsPerTurn is < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxToolCallsPerTurn),
                "Max tool calls per turn must be at least 1 when set.");
        }
    }

    private static void ValidateCrewMemberLimitFields(List<CrewMemberLimitDto>? crewMemberLimits)
    {
        if (crewMemberLimits == null)
        {
            return;
        }

        foreach (var limit in crewMemberLimits)
        {
            if (limit.MaxToolCallsPerInvocation is < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(crewMemberLimits),
                    $"Max tool calls per invocation must be at least 1 when set (assistant {limit.AssistantId}).");
            }
        }
    }

    private static int? ResolveCrewMemberLimit(Guid assistantId, List<CrewMemberLimitDto>? crewMemberLimits) =>
        crewMemberLimits?.FirstOrDefault(l => l.AssistantId == assistantId)?.MaxToolCallsPerInvocation;

    private static bool? ResolveCrewMemberExcludeTurnContext(Guid assistantId, List<CrewMemberLimitDto>? crewMemberLimits) =>
        crewMemberLimits?.FirstOrDefault(l => l.AssistantId == assistantId)?.ExcludeCurrentTurnToolContext;

    private Assistant CreateAssistantEntity(
        AssistantKind kind,
        string name,
        string description,
        string? instructions,
        string? homePageMarkdown, // Only used for guides
        string? modelId,
        float? temperature,
        double? topP,
        string? reasoningEffort,
        string? samplingParametersJson,
        byte[]? avatarImageBytes,
        string? avatarContentType,
        List<Guid>? toolIds,
        List<CustomToolDto>? customTools,
        List<ContextOptionDto>? contextOptions,
        List<FileUploadDto>? files,
        List<string>? conversationStarters,
        List<Guid>? crewMemberIds,
        int? maxToolCallsPerTurn,
        List<CrewMemberLimitDto>? crewMemberLimits,
        Guid? ownerTeamId = null)
    {
        var assistant = new Assistant
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            OwnerTeamId = ownerTeamId,
            Name = name,
            Description = description,
            Instructions = instructions,
            HomePageMarkdown = kind == AssistantKind.Guide ? homePageMarkdown : null,
            ModelId = modelId,
            Temperature = temperature,
            TopP = topP,
            ReasoningEffort = string.IsNullOrWhiteSpace(reasoningEffort) ? null : reasoningEffort.Trim(),
            SamplingParametersJson = string.IsNullOrWhiteSpace(samplingParametersJson) ? null : samplingParametersJson,
            MaxToolCallsPerTurn = maxToolCallsPerTurn,
            AvatarImageBytes = avatarImageBytes,
            AvatarContentType = avatarContentType,
            Created = DateTime.UtcNow
        };

        // Add tool assignments
        if (toolIds != null)
        {
            foreach (var toolId in toolIds)
            {
                assistant.Tools.Add(new AssistantTool
                {
                    AssistantId = assistant.Id,
                    ToolId = toolId
                });
            }
        }

        // Add custom tools (OpenAPI schemas with optional auth)
        if (customTools != null)
        {
            var duplicateSchemaNames = customTools
                .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicateSchemaNames.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Duplicate OpenAPI schema names are not allowed: {string.Join(", ", duplicateSchemaNames)}");
            }

            ValidateMcpAssistantConstraints(customTools);

            foreach (var customTool in customTools)
            {
                AssistantAuthProvider? authProvider = null;
                
                // Create auth provider if configured
                if (customTool.AuthConfig != null)
                {
                    if (string.IsNullOrEmpty(customTool.ApiHost))
                        throw new InvalidOperationException(
                            $"OpenAPI schema '{customTool.Name}' has an auth configuration but no ApiHost. ApiHost is required for auth.");

                    authProvider = new AssistantAuthProvider
                    {
                        Id = Guid.NewGuid(),
                        ProviderId = customTool.ApiHost,
                        AuthType = customTool.AuthConfig.AuthType,
                        ClientId = customTool.AuthConfig.ClientId,
                        Tenant = customTool.AuthConfig.Tenant,
                        HeaderName = customTool.AuthConfig.HeaderName,
                        ValueTemplate = customTool.AuthConfig.ValueTemplate,
                        UserConfigPolicy = customTool.AuthConfig.UserConfigPolicy ?? "none" // Default to "none"
                    };

                    if (customTool.AuthConfig.Scopes != null)
                    {
                        foreach (var scope in customTool.AuthConfig.Scopes)
                        {
                            authProvider.Scopes.Add(new AssistantAuthScope
                            {
                                AssistantAuthProviderId = authProvider.Id,
                                Scope = scope
                            });
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(customTool.Name))
                    throw new ArgumentException("Custom tool name is required.");
                if (string.IsNullOrWhiteSpace(customTool.ApiHost))
                    throw new ArgumentException($"API Host is required for custom tool '{customTool.Name}'.");
                if (string.IsNullOrWhiteSpace(customTool.OpenApiSpec))
                    throw new ArgumentException($"OpenAPI specification is required for custom tool '{customTool.Name}'.");

                var normalizedOpenApiSpec = ToolSourceValidator.NormalizeDescriptor(customTool.OpenApiSpec);

                ToolSourceValidator.EnsurePublishableOrThrow(normalizedOpenApiSpec, customTool.Name);

                var schema = new AssistantOpenApiSchema
                {
                    Id = Guid.NewGuid(),
                    AssistantId = assistant.Id,
                    Name = customTool.Name,
                    ApiHost = customTool.ApiHost,
                    SpecificationJson = normalizedOpenApiSpec,
                    AuthProvider = authProvider
                };

                // Parse operations from the OpenAPI spec
                List<AssistantOpenApiOperation> operations;
                try
                {
                    operations = ParseOpenApiOperations(schema.Id, normalizedOpenApiSpec, _logger);
                }
                catch (InvalidOperationException ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to parse OpenAPI operations for assistant {AssistantId} schema {SchemaId} custom tool {ToolName}",
                        assistant.Id,
                        schema.Id,
                        LogValueSanitizer.Sanitize(customTool.Name));
                    throw;
                }
                foreach (var operation in operations)
                {
                    schema.Operations.Add(operation);
                }

                assistant.OpenApiSchemas.Add(schema);
            }
        }

        // Add context options
        if (contextOptions != null)
        {
            foreach (var option in contextOptions)
            {
                assistant.ContextOptions.Add(new AssistantContextOption
                {
                    AssistantId = assistant.Id,
                    Key = option.Key,
                    Value = option.Value
                });
            }
        }

        // Auto-enable "Set Context Options" tool if any context options have empty values
        Guid setContextOptionsToolId = new ("b0000000-0000-0000-0000-00000000000c");
        
        var hasEmptyContextOptions = contextOptions?.Any(opt => string.IsNullOrWhiteSpace(opt.Value)) ?? false;
        
        if (hasEmptyContextOptions && !(toolIds?.Contains(setContextOptionsToolId) ?? false))
        {
            // Add the tool if not already present
            assistant.Tools.Add(new AssistantTool
            {
                AssistantId = assistant.Id,
                ToolId = setContextOptionsToolId
            });
        }

        // Add files
        if (files != null && files.Count > 0)
        {
            foreach (var fileDto in files)
            {
                // Validate file data
                if (fileDto.ContentBytes == null || fileDto.ContentBytes.Length == 0)
                {
                    _logger.LogWarning("Skipping file upload with empty content: {RelativePath}", LogValueSanitizer.Sanitize(fileDto.RelativePath));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(fileDto.RelativePath))
                {
                    _logger.LogWarning("Skipping file upload with empty relative path");
                    continue;
                }

                try
                {
                    assistant.Files.Add(new AssistantFile
                    {
                        Id = Guid.NewGuid(),
                        AssistantId = assistant.Id,
                        FolderKind = fileDto.FolderKind,
                        VectorStoreName = fileDto.VectorStoreName,
                        RelativePath = fileDto.RelativePath,
                        ContentBytes = fileDto.ContentBytes,
                        ContentType = fileDto.ContentType,
                        Created = DateTime.UtcNow
                    });
                    
                    _logger.LogInformation("Added file to create queue: {RelativePath} ({Size} bytes, FolderKind: {FolderKind})", 
                        LogValueSanitizer.Sanitize(fileDto.RelativePath), fileDto.ContentBytes.Length, LogValueSanitizer.Sanitize(fileDto.FolderKind));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to add file to create queue: {RelativePath}", LogValueSanitizer.Sanitize(fileDto.RelativePath));
                    throw new InvalidOperationException($"Failed to upload file '{fileDto.RelativePath}': {ex.Message}", ex);
                }
            }
        }

        GuideExecutablePayload.EnsureRunPythonToolForSkillPayload(assistant);
        GuideExecutablePayload.EnsureFilesContextOption(assistant);

        // Add conversation starters
        if (conversationStarters != null)
        {
            for (int i = 0; i < conversationStarters.Count; i++)
            {
                assistant.ConversationStarters.Add(new AssistantConversationStarter
                {
                    Id = Guid.NewGuid(),
                    AssistantId = assistant.Id,
                    Prompt = conversationStarters[i],
                    OrderIndex = i
                });
            }
        }

        // Add crew members (guides only)
        if (kind == AssistantKind.Guide && crewMemberIds is { Count: > 0 })
        {
            foreach (var crewAssistantId in crewMemberIds)
            {
                assistant.CrewMembers.Add(new GuideMember
                {
                    GuideId = assistant.Id,
                    AssistantId = crewAssistantId,
                    DisplayOrder = crewMemberIds.IndexOf(crewAssistantId),
                    MaxToolCallsPerInvocation = ResolveCrewMemberLimit(crewAssistantId, crewMemberLimits),
                    ExcludeCurrentTurnToolContext = ResolveCrewMemberExcludeTurnContext(crewAssistantId, crewMemberLimits) ?? false
                });
            }
        }

        return assistant;
    }

    /// <summary>
    /// Core logic for updating an assistant or guide entity. Handles all shared logic.
    /// Returns the updated entity for caller to build response DTOs.
    /// </summary>
    /// <summary>
    /// Copies a row (and its dependent collections) into a new row in the same
    /// scope under a unique "name (copy)" name. Crew memberships are copied by
    /// reference (crew rows stay in scope: validated on create/update).
    /// </summary>
    private async Task<Assistant> DuplicateAssistantEntityAsync(Assistant source, Guid? teamId)
    {
        var baseName = source.Name + " (copy)";
        var name = baseName;
        var suffix = 2;
        while (await _context.Assistants.AsNoTracking().AnyAsync(a =>
                   a.Name.ToLower() == name.ToLower()
                   && (teamId == null ? a.OwnerTeamId == null : a.OwnerTeamId == teamId.Value)))
        {
            name = $"{baseName} {suffix++}";
        }

        var copy = new Assistant
        {
            Id = Guid.NewGuid(),
            Kind = source.Kind,
            OwnerTeamId = teamId,
            Name = name,
            Description = source.Description,
            Instructions = source.Instructions,
            HomePageMarkdown = source.HomePageMarkdown,
            ModelId = source.ModelId,
            Temperature = source.Temperature,
            TopP = source.TopP,
            ReasoningEffort = source.ReasoningEffort,
            SamplingParametersJson = source.SamplingParametersJson,
            MaxToolCallsPerTurn = source.MaxToolCallsPerTurn,
            AvatarImageBytes = source.AvatarImageBytes,
            AvatarContentType = source.AvatarContentType,
            IsActive = true,
            Created = DateTime.UtcNow
        };

        _context.Assistants.Add(copy);
        await _context.SaveChangesAsync();

        var sourceTools = await _context.AssistantTools
            .Where(t => t.AssistantId == source.Id).ToListAsync();
        foreach (var tool in sourceTools)
        {
            _context.AssistantTools.Add(new AssistantTool
            {
                AssistantId = copy.Id,
                ToolId = tool.ToolId,
                Created = DateTime.UtcNow
            });
        }

        var sourceContextOptions = await _context.AssistantContextOptions
            .Where(c => c.AssistantId == source.Id).ToListAsync();
        foreach (var option in sourceContextOptions)
        {
            _context.AssistantContextOptions.Add(new AssistantContextOption
            {
                AssistantId = copy.Id,
                Key = option.Key,
                Value = option.Value,
                Created = DateTime.UtcNow
            });
        }

        var sourceStarters = await _context.AssistantConversationStarters
            .Where(c => c.AssistantId == source.Id).ToListAsync();
        foreach (var starter in sourceStarters)
        {
            _context.AssistantConversationStarters.Add(new AssistantConversationStarter
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                Prompt = starter.Prompt,
                OrderIndex = starter.OrderIndex,
                Created = DateTime.UtcNow
            });
        }

        var sourceFiles = await _context.AssistantFiles
            .Where(f => f.AssistantId == source.Id).ToListAsync();
        foreach (var file in sourceFiles)
        {
            _context.AssistantFiles.Add(new AssistantFile
            {
                Id = Guid.NewGuid(),
                AssistantId = copy.Id,
                FolderKind = file.FolderKind,
                VectorStoreName = file.VectorStoreName,
                RelativePath = file.RelativePath,
                ContentBytes = file.ContentBytes,
                ContentType = file.ContentType,
                Created = DateTime.UtcNow
            });
        }

        if (source.Kind == AssistantKind.Guide)
        {
            var sourceCrew = await _context.GuideMembers
                .Where(m => m.GuideId == source.Id).ToListAsync();
            foreach (var member in sourceCrew)
            {
                _context.GuideMembers.Add(new GuideMember
                {
                    GuideId = copy.Id,
                    AssistantId = member.AssistantId,
                    DisplayOrder = member.DisplayOrder,
                    MaxToolCallsPerInvocation = member.MaxToolCallsPerInvocation,
                    ExcludeCurrentTurnToolContext = member.ExcludeCurrentTurnToolContext,
                    Created = DateTime.UtcNow
                });
            }
        }

        await _context.SaveChangesAsync();

        AssistantDefinitionCacheInvalidator.Invalidate(copy.Name, teamId);
        return copy;
    }

    private async Task<Assistant> UpdateAssistantEntityAsync(
        Guid assistantId,
        AssistantKind kind,
        string name,
        string description,
        string? instructions,
        string? homePageMarkdown, // Only used for guides
        string? modelId,
        float? temperature,
        double? topP,
        string? reasoningEffort,
        string? samplingParametersJson,
        byte[]? avatarImageBytes,
        string? avatarContentType,
        List<Guid>? toolIds,
        List<CustomToolDto>? customTools,
        List<ContextOptionDto>? contextOptions,
        List<Guid>? fileIdsToKeep,
        List<FileUploadDto>? filesToAdd,
        List<AssistantSkillSaveDto>? skills,
        List<string>? conversationStarters,
        List<Guid>? crewMemberIds,
        int? maxToolCallsPerTurn,
        List<CrewMemberLimitDto>? crewMemberLimits,
        Guid? ownerTeamId = null)
    {
        // Load ONLY the entity, no child collections
        var assistant = await _context.Assistants
            .Where(a => a.Id == assistantId && a.Kind == kind)
            .FirstOrDefaultAsync()
            ?? throw new KeyNotFoundException($"{kind} {assistantId} not found");

        // Update ONLY the main entity properties
        assistant.Name = name;
        assistant.Description = description;
        assistant.Instructions = instructions;
        assistant.HomePageMarkdown = kind == AssistantKind.Guide ? homePageMarkdown : null;
        assistant.ModelId = modelId;
        assistant.Temperature = temperature;
        assistant.TopP = topP;
        assistant.ReasoningEffort = string.IsNullOrWhiteSpace(reasoningEffort) ? null : reasoningEffort.Trim();
        assistant.SamplingParametersJson = string.IsNullOrWhiteSpace(samplingParametersJson) ? null : samplingParametersJson;
        assistant.MaxToolCallsPerTurn = maxToolCallsPerTurn;
        assistant.Updated = DateTime.UtcNow;

        // Update avatar: empty array clears it, non-empty sets it, null leaves unchanged
        if (avatarImageBytes != null)
        {
            if (avatarImageBytes.Length > 0)
            {
                assistant.AvatarImageBytes = avatarImageBytes;
                assistant.AvatarContentType = avatarContentType;
            }
            else
            {
                // Empty array means clear the avatar
                assistant.AvatarImageBytes = null;
                assistant.AvatarContentType = null;
            }
        }

        await _context.SaveChangesAsync();

        // Now handle child collections using ExecuteDeleteAsync to avoid change tracking issues
        
        // Delete and recreate Tools
        if (toolIds != null)
        {
            await _context.AssistantTools.Where(t => t.AssistantId == assistantId).ExecuteDeleteAsync();
            foreach (var toolId in toolIds)
            {
                await _context.AssistantTools.AddAsync(new AssistantTool
                {
                    AssistantId = assistantId,
                    ToolId = toolId
                });
            }
        }

        // Delete and recreate OpenAPI Schemas (custom tools with optional auth)
        if (customTools != null)
        {
            // --- Validate everything BEFORE touching the database ---

            var duplicateSchemaNames = customTools
                .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicateSchemaNames.Count > 0)
                throw new InvalidOperationException(
                    $"Duplicate OpenAPI schema names are not allowed: {string.Join(", ", duplicateSchemaNames)}");

            ValidateMcpAssistantConstraints(customTools);

            foreach (var tool in customTools)
            {
                if (string.IsNullOrEmpty(tool.ApiHost))
                    throw new InvalidOperationException(
                        $"OpenAPI schema '{tool.Name}' is missing a server URL / ApiHost.");
            }

            // Fetch existing schemas to build secret lookup dictionaries
            var existingSchemas = await _context.AssistantOpenApiSchemas
                .Include(s => s.AuthProvider)
                .Where(s => s.AssistantId == assistantId)
                .ToListAsync();

            // 1. By ProviderId — primary match (DomainAuth uses ProviderId at runtime)
            var existingSecretsByProviderId = existingSchemas
                .Where(s => s.AuthProvider != null && !string.IsNullOrEmpty(s.AuthProvider.ValueTemplate))
                .GroupBy(s => s.AuthProvider!.ProviderId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.First().AuthProvider!.ValueTemplate!,
                    StringComparer.OrdinalIgnoreCase
                );

            // 2. By ApiHost — secondary match when ProviderId doesn't align
            var existingSecretsByApiHost = existingSchemas
                .Where(s => s.AuthProvider != null && !string.IsNullOrEmpty(s.ApiHost) && !string.IsNullOrEmpty(s.AuthProvider.ValueTemplate))
                .GroupBy(s => s.ApiHost, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.First().AuthProvider!.ValueTemplate!,
                    StringComparer.OrdinalIgnoreCase
                );

            // Stage deletions via EF change tracking so they are part of the same
            // SaveChangesAsync transaction as the inserts. ExecuteDeleteAsync commits
            // immediately outside that transaction — if SaveChangesAsync later fails the
            // schemas are gone permanently. RemoveRange keeps everything atomic.
            var existingAuthProviders = existingSchemas
                .Where(s => s.AuthProvider != null)
                .Select(s => s.AuthProvider!)
                .ToList();
            _context.AssistantOpenApiSchemas.RemoveRange(existingSchemas);
            _context.AssistantAuthProviders.RemoveRange(existingAuthProviders);
            
            for (int index = 0; index < customTools.Count; index++)
            {
                var customTool = customTools[index];
                AssistantAuthProvider? authProvider = null;
                
                // Create auth provider if configured
                if (customTool.AuthConfig != null)
                {
                    if (string.IsNullOrWhiteSpace(customTool.ApiHost))
                        throw new ArgumentException($"API Host is required for custom tool '{customTool.Name}' when auth is configured.");

                    var providerId = customTool.ApiHost;
                    var valueTemplate = customTool.AuthConfig.ValueTemplate;
                    
                    // If ValueTemplate is the masked sentinel, resolve it from existing secrets
                    const string maskedValue = "••••••••";
                    if (valueTemplate == maskedValue)
                    {
                        // Match by ProviderId (primary — this is the runtime matching key used by DomainAuth)
                        if (existingSecretsByProviderId.TryGetValue(providerId, out var secretByProviderId))
                        {
                            valueTemplate = secretByProviderId;
                        }
                        // Match by ApiHost (secondary — handles cases where the ProviderId record changed)
                        else if (existingSecretsByApiHost.TryGetValue(customTool.ApiHost, out var secretByApiHost))
                        {
                            valueTemplate = secretByApiHost;
                        }
                        else
                        {
                            _logger.LogWarning(
                                "Could not find existing secret for masked ValueTemplate. Schema: {SchemaName}, ApiHost: {ApiHost}. Auth will be cleared.",
                                LogValueSanitizer.Sanitize(customTool.Name),
                                LogValueSanitizer.Sanitize(customTool.ApiHost)
                            );
                            valueTemplate = null;
                        }
                    }
                    
                    // Never write the mask to the database
                    if (valueTemplate == maskedValue)
                    {
                        _logger.LogError(
                            "Attempted to save masked value to database. Schema: {SchemaName}, ApiHost: {ApiHost}. Setting to null.",
                            LogValueSanitizer.Sanitize(customTool.Name),
                            LogValueSanitizer.Sanitize(customTool.ApiHost)
                        );
                        valueTemplate = null;
                    }
                    
                    authProvider = new AssistantAuthProvider
                    {
                        ProviderId = providerId,
                        AuthType = customTool.AuthConfig.AuthType,
                        ClientId = customTool.AuthConfig.ClientId,
                        Tenant = customTool.AuthConfig.Tenant,
                        HeaderName = customTool.AuthConfig.HeaderName,
                        // Never save the mask as the actual value - explicit validation ensures this
                        ValueTemplate = valueTemplate,
                        UserConfigPolicy = customTool.AuthConfig.UserConfigPolicy ?? "none" // Default to "none"
                    };

                    if (customTool.AuthConfig.Scopes != null)
                    {
                        foreach (var scope in customTool.AuthConfig.Scopes)
                        {
                            authProvider.Scopes.Add(new AssistantAuthScope
                            {
                                AssistantAuthProviderId = authProvider.Id,
                                Scope = scope
                            });
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(customTool.Name))
                    throw new ArgumentException("Custom tool name is required.");
                if (string.IsNullOrWhiteSpace(customTool.ApiHost))
                    throw new ArgumentException($"API Host is required for custom tool '{customTool.Name}'.");
                if (string.IsNullOrWhiteSpace(customTool.OpenApiSpec))
                    throw new ArgumentException($"OpenAPI specification is required for custom tool '{customTool.Name}'.");

                var normalizedOpenApiSpec = ToolSourceValidator.NormalizeDescriptor(customTool.OpenApiSpec);

                ToolSourceValidator.EnsurePublishableOrThrow(normalizedOpenApiSpec, customTool.Name);

                var schema = new AssistantOpenApiSchema
                {
                    Id = Guid.NewGuid(),
                    AssistantId = assistantId,
                    Name = customTool.Name,
                    ApiHost = customTool.ApiHost,
                    SpecificationJson = normalizedOpenApiSpec,
                    AuthProvider = authProvider
                };

                // Parse operations from the OpenAPI spec
                // Note: Operations are parsed from the full SpecificationJson, not from individual operation rows
                // The AssistantOpenApiOperations table is primarily for UI editing/preview
                List<AssistantOpenApiOperation> operations;
                try
                {
                    operations = ParseOpenApiOperations(schema.Id, normalizedOpenApiSpec, _logger);
                }
                catch (InvalidOperationException ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to parse OpenAPI operations for assistant {AssistantId} schema {SchemaId} custom tool {ToolName}",
                        assistantId,
                        schema.Id,
                        LogValueSanitizer.Sanitize(customTool.Name));
                    throw;
                }
                foreach (var operation in operations)
                {
                    schema.Operations.Add(operation);
                }

                await _context.AssistantOpenApiSchemas.AddAsync(schema);
            }
        }

        // Delete and recreate Context Options
        if (contextOptions != null)
        {
            await _context.AssistantContextOptions.Where(o => o.AssistantId == assistantId).ExecuteDeleteAsync();
            foreach (var option in contextOptions)
            {
                await _context.AssistantContextOptions.AddAsync(new AssistantContextOption
                {
                    AssistantId = assistantId,
                    Key = option.Key,
                    Value = option.Value
                });
            }

            // Auto-enable "Set Context Options" tool if any context options have empty values
            var setContextOptionsToolId = new Guid("b0000000-0000-0000-0000-00000000000c");
            var hasEmptyContextOptions = contextOptions.Any(opt => string.IsNullOrWhiteSpace(opt.Value));
            
            if (hasEmptyContextOptions && !(toolIds?.Contains(setContextOptionsToolId) ?? false))
            {
                // Add the tool if not already present
                await _context.AssistantTools.AddAsync(new AssistantTool
                {
                    AssistantId = assistantId,
                    ToolId = setContextOptionsToolId
                });
            }
        }

        // Update Files incrementally (non-skill files via fileIdsToKeep; skills via skills DTO)
        if (fileIdsToKeep != null || filesToAdd != null || skills != null)
        {
            SkillDtoBuilder.ValidateSkillSavePayload(skills);

            if (fileIdsToKeep != null || skills != null)
            {
                var skillFileIdsToKeep = SkillDtoBuilder.CollectSkillFileIdsToKeep(skills);
                var existingFiles = await _context.AssistantFiles
                    .Where(f => f.AssistantId == assistantId)
                    .Select(f => new { f.Id, f.FolderKind })
                    .ToListAsync();

                var fileIdsToDelete = existingFiles
                    .Where(f =>
                    {
                        var isSkill = string.Equals(
                            f.FolderKind, "Skill", StringComparison.OrdinalIgnoreCase);
                        if (isSkill)
                        {
                            if (kind == AssistantKind.Assistant)
                            {
                                return fileIdsToKeep != null && !fileIdsToKeep.Contains(f.Id);
                            }

                            if (!SkillDtoBuilder.ShouldPruneGuideSkillFiles(skills))
                            {
                                return false;
                            }

                            return !skillFileIdsToKeep.Contains(f.Id);
                        }

                        return fileIdsToKeep != null && !fileIdsToKeep.Contains(f.Id);
                    })
                    .Select(f => f.Id)
                    .ToList();

                if (fileIdsToDelete.Count > 0)
                {
                    await _context.DocumentChunks
                        .Where(dc => dc.AssistantFileId.HasValue
                                     && fileIdsToDelete.Contains(dc.AssistantFileId.Value))
                        .ExecuteDeleteAsync();

                    await _context.AssistantFiles
                        .Where(f => fileIdsToDelete.Contains(f.Id))
                        .ExecuteDeleteAsync();
                }
            }
            
            // Add new files
            if (filesToAdd != null && filesToAdd.Count > 0)
            {
                var newlyAddedFiles = new List<AssistantFile>();
                foreach (var fileDto in filesToAdd)
                {
                    // Validate file data
                    if (fileDto.ContentBytes == null || fileDto.ContentBytes.Length == 0)
                    {
                        _logger.LogWarning("Skipping file upload with empty content: {RelativePath}", LogValueSanitizer.Sanitize(fileDto.RelativePath));
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(fileDto.RelativePath))
                    {
                        _logger.LogWarning("Skipping file upload with empty relative path");
                        continue;
                    }

                    try
                    {
                        var assistantFile = new AssistantFile
                        {
                            AssistantId = assistantId,
                            FolderKind = fileDto.FolderKind,
                            VectorStoreName = fileDto.VectorStoreName,
                            RelativePath = fileDto.RelativePath,
                            ContentBytes = fileDto.ContentBytes,
                            ContentType = fileDto.ContentType
                        };
                        
                        await _context.AssistantFiles.AddAsync(assistantFile);
                        newlyAddedFiles.Add(assistantFile);
                        
                        _logger.LogInformation("Added file to upload queue: {RelativePath} ({Size} bytes, FolderKind: {FolderKind})", 
                            LogValueSanitizer.Sanitize(fileDto.RelativePath), fileDto.ContentBytes.Length, LogValueSanitizer.Sanitize(fileDto.FolderKind));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to add file to upload queue: {RelativePath}", LogValueSanitizer.Sanitize(fileDto.RelativePath));
                        throw new InvalidOperationException($"Failed to upload file '{fileDto.RelativePath}': {ex.Message}", ex);
                    }
                }
                
                if (newlyAddedFiles.Count > 0)
                {
                    // Save to get file IDs
                    await _context.SaveChangesAsync();
                    _logger.LogInformation("Successfully saved {Count} file(s) for assistant {AssistantId}", newlyAddedFiles.Count, assistantId);
                }
                
                // Trigger markdown extraction for VectorStore files
                foreach (var file in newlyAddedFiles.Where(f => f.FolderKind == "VectorStore"))
                {
                    try
                    {
                        await _markdownExtractionService.CreateAssistantFileMarkdownShadowAsync(file.Id);
                        _logger.LogInformation("Created markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                            file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to create markdown shadow for AssistantFile {AssistantFileId} ({RelativePath})", 
                            file.Id, LogValueSanitizer.Sanitize(file.RelativePath));
                        // Don't fail the update - extraction will be retried
                    }
                }
            }

            if (skills is { Count: > 0 })
            {
                await _assistantSkillMetaSync.SyncFromSkillSavesAsync(assistantId, skills);
            }
            else
            {
                await _assistantSkillMetaSync.SyncAssistantAsync(assistantId);
            }
        }

        // Delete and recreate Conversation Starters
        if (conversationStarters != null)
        {
            await _context.AssistantConversationStarters.Where(c => c.AssistantId == assistantId).ExecuteDeleteAsync();
            for (int i = 0; i < conversationStarters.Count; i++)
            {
                await _context.AssistantConversationStarters.AddAsync(new AssistantConversationStarter
                {
                    AssistantId = assistantId,
                    Prompt = conversationStarters[i],
                    OrderIndex = i
                });
            }
        }

        // Delete and recreate Crew Members (guides only)
        if (kind == AssistantKind.Guide && crewMemberIds != null)
        {
            await _context.GuideMembers.Where(m => m.GuideId == assistantId).ExecuteDeleteAsync();
            for (int i = 0; i < crewMemberIds.Count; i++)
            {
                await _context.GuideMembers.AddAsync(new GuideMember
                {
                    GuideId = assistantId,
                    AssistantId = crewMemberIds[i],
                    DisplayOrder = i,
                    MaxToolCallsPerInvocation = ResolveCrewMemberLimit(crewMemberIds[i], crewMemberLimits),
                    ExcludeCurrentTurnToolContext = ResolveCrewMemberExcludeTurnContext(crewMemberIds[i], crewMemberLimits) ?? false
                });
            }
        }

        if (filesToAdd is { Count: > 0 }
            && GuideExecutablePayload.NewUploadsHaveNotebookPayload(filesToAdd))
        {
            await GuideExecutablePayload.EnsureFilesContextOptionAsync(_context, assistantId);
        }

        await GuideExecutablePayload.EnsureRunPythonToolForSkillPayloadAsync(_context, assistantId);

        await _context.SaveChangesAsync();

        // Invalidate caches to ensure updated assistant definition and OpenAPI schemas are reloaded
        AssistantDefinitionCacheInvalidator.Invalidate(assistant.Name);

        return assistant;
    }

    /// <summary>
    /// Parses an OpenAPI specification and creates AssistantOpenApiOperation entities.
    /// Each operation (path+method) becomes a separate entity with its tool definition and schema fragment.
    /// </summary>
    private static List<AssistantOpenApiOperation> ParseOpenApiOperations(Guid schemaId, string openApiSpecJson, ILogger logger)
    {
        var operations = new List<AssistantOpenApiOperation>();

        try
        {
            // Validate and parse the OpenAPI spec
            var validationResult = OpenApiHelper.ValidateAndParseOpenApiSpec(openApiSpecJson);
            if (!validationResult.Status || validationResult.Spec == null)
            {
                throw new InvalidOperationException($"Invalid OpenAPI spec: {validationResult.Message}");
            }

            var spec = validationResult.Spec;
            var root = spec.RootElement;

            // Get tool definitions from the spec
            var toolDefinitions = OpenApiHelper.GetToolDefinitionsFromSchema(spec);

            // Iterate through paths and methods to extract operations
            if (!root.TryGetProperty("paths", out var paths))
            {
                return operations;
            }

            foreach (var pathProperty in paths.EnumerateObject())
            {
                var path = pathProperty.Name;

                foreach (var methodProperty in pathProperty.Value.EnumerateObject())
                {
                    var method = methodProperty.Name.ToUpper();
                    var operationObj = methodProperty.Value;

                    // Extract operation ID
                    string operationId;
                    if (operationObj.TryGetProperty("operationId", out var opId))
                    {
                        if (opId.ValueKind != JsonValueKind.String)
                        {
                            throw new InvalidOperationException(
                                $"OpenAPI operationId for {method} {path} must be a string, but was {opId.ValueKind}.");
                        }
                        operationId = opId.GetString() ?? string.Empty;
                    }
                    else
                    {
                        operationId = $"{method}_{path}";
                    }

                    if (string.IsNullOrEmpty(operationId))
                    {
                        continue;
                    }

                    // Extract summary
                    var summary = operationObj.TryGetProperty("summary", out var summaryEl)
                        ? summaryEl.ValueKind == JsonValueKind.String ? summaryEl.GetString() : null
                        : operationObj.TryGetProperty("description", out var descEl)
                        ? descEl.ValueKind == JsonValueKind.String ? descEl.GetString() : null
                        : null;

                    // Find the matching tool definition
                    var toolDef = toolDefinitions.FirstOrDefault(t => 
                        t.Function?.AsObject?.Name == operationId);

                    if (toolDef == null)
                    {
                        continue;
                    }

                    // Serialize the tool definition to JSON
                    var toolDefJson = JsonSerializer.Serialize(toolDef);

                    // Create schema fragment containing this specific operation
                    var schemaFragment = new
                    {
                        path,
                        method = method.ToLower(),
                        operation = JsonDocument.Parse(operationObj.GetRawText()).RootElement
                    };

                    var schemaFragmentJson = JsonSerializer.Serialize(schemaFragment, JsonIndentedOptions);

                    // Create the operation entity
                    operations.Add(new AssistantOpenApiOperation
                    {
                        Id = Guid.NewGuid(),
                        SchemaId = schemaId,
                        OperationId = operationId,
                        Method = method,
                        Path = path,
                        Summary = summary,
                        ToolDefinitionJson = toolDefJson,
                        SchemaFragmentJson = schemaFragmentJson,
                        Created = DateTime.UtcNow
                    });
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to parse OpenAPI operations for schema {SchemaId}. OpenApiSpec length {OpenApiSpecLength}",
                schemaId,
                openApiSpecJson?.Length ?? 0);
            throw new InvalidOperationException($"Failed to parse OpenAPI operations: {ex.Message}", ex);
        }

        return operations;
    }

    private static List<FileUploadDto>? MergeCreateFiles(
        List<FileUploadDto>? files,
        List<AssistantSkillSaveDto>? skills)
    {
        SkillDtoBuilder.ValidateSkillSavePayload(skills);
        var merged = new List<FileUploadDto>();
        if (files is { Count: > 0 })
        {
            merged.AddRange(files);
        }

        merged.AddRange(SkillDtoBuilder.FlattenSkillUploads(skills));
        return merged.Count > 0 ? merged : null;
    }

    private static List<FileUploadDto>? MergeUpdateFiles(
        List<FileUploadDto>? filesToAdd,
        List<AssistantSkillSaveDto>? skills)
    {
        SkillDtoBuilder.ValidateSkillSavePayload(skills);
        var merged = new List<FileUploadDto>();
        if (filesToAdd is { Count: > 0 })
        {
            merged.AddRange(filesToAdd);
        }

        merged.AddRange(SkillDtoBuilder.FlattenSkillUploads(skills));
        return merged.Count > 0 ? merged : null;
    }

    #endregion
}

