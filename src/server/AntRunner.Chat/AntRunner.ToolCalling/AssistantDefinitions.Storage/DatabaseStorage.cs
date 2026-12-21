using GuideAntsApi.DataModel.Database;
using System.Text;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using AntRunner.ToolCalling.Functions;

namespace AntRunner.ToolCalling.AssistantDefinitions.Storage
{
    /// <summary>
    /// Loads assistant definitions from the database.
    /// </summary>
    public class DatabaseStorage
    {
        public const int MaxSkillsPerAssistant = 50;

        private static readonly ILogger Logger = ToolCallingDiagnostics.CreateLogger<DatabaseStorage>();

        /// <summary>
        /// Creates a new ApplicationDbContext instance using connection string from environment.
        /// The connection string must be set in environment variables (done in Program.cs).
        /// </summary>
        private static ApplicationDbContext CreateContext()
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings:DefaultConnection");
            if (string.IsNullOrEmpty(connectionString))
            {
                throw new InvalidOperationException("Database connection string not found in environment variables. Ensure ConnectionStrings__DefaultConnection is set.");
            }

            var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
            ApplicationDbContextOptions.Configure(optionsBuilder, DatabaseProviderSettings.FromEnvironment(), connectionString, new DbProviderTuning(60, false, false));
            return new ApplicationDbContext(optionsBuilder.Options);
        }

        /// <summary>
        /// Scope predicate for name resolution: a team row first (when a team is
        /// known), then the global row. A row owned by a different team never
        /// matches. When no team is known only global rows resolve.
        /// </summary>
        private static System.Linq.Expressions.Expression<Func<Assistant, bool>> ScopeFilter(string assistantName, Guid? teamId)
        {
            if (teamId.HasValue && teamId.Value != Guid.Empty)
            {
                return a => a.Name == assistantName && a.IsActive
                    && (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null);
            }
            return a => a.Name == assistantName && a.IsActive && a.OwnerTeamId == null;
        }

        private static System.Linq.Expressions.Expression<Func<Assistant, bool>> ScopeFilter(string assistantName, Guid? teamId, bool requireActive)
        {
            if (teamId.HasValue && teamId.Value != Guid.Empty)
            {
                return requireActive
                    ? a => a.Name == assistantName && a.IsActive && (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null)
                    : a => a.Name == assistantName && (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null);
            }
            return requireActive
                ? a => a.Name == assistantName && a.IsActive && a.OwnerTeamId == null
                : a => a.Name == assistantName && a.OwnerTeamId == null;
        }

        private static IOrderedQueryable<Assistant> OrderTeamFirst(IQueryable<Assistant> query, Guid? teamId)
        {
            if (teamId.HasValue && teamId.Value != Guid.Empty)
            {
                // Team rows (OwnerTeamId == teamId) sort before global rows (null).
                return query.OrderBy(a => a.OwnerTeamId == null);
            }
            return query.OrderBy(a => false);
        }

        /// <summary>
        /// Resolves the team that owns a project, or null when the project has
        /// no team (or does not exist).
        /// </summary>
        public static async Task<Guid?> GetTeamIdFromProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default)
        {
            try
            {
                using var context = CreateContext();
                return await context.Projects
                    .AsNoTracking()
                    .Where(p => p.Id == projectId)
                    .Select(p => (Guid?)p.TeamId)
                    .FirstOrDefaultAsync(cancellationToken);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets avatar bytes and content type for an assistant.
        /// Returns null if not found in database.
        /// </summary>
        public static async Task<(byte[] Bytes, string ContentType)?> GetAssistantAvatarAsync(string assistantName, Guid? teamId = null, CancellationToken cancellationToken = default)
        {
            try
            {
                using var context = CreateContext();

                var avatar = await OrderTeamFirst(context.Assistants
                    .AsNoTracking()
                    .Where(ScopeFilter(assistantName, teamId)), teamId)
                    .Select(a => new { a.AvatarImageBytes, a.AvatarContentType })
                    .FirstOrDefaultAsync(cancellationToken);

                if (avatar?.AvatarImageBytes != null && !string.IsNullOrEmpty(avatar.AvatarContentType))
                {
                    return (avatar.AvatarImageBytes, avatar.AvatarContentType);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets conversation starters for an assistant.
        /// Returns null if not found in database.
        /// </summary>
        public static async Task<List<string>?> GetAssistantConversationStartersAsync(string assistantName, Guid? teamId = null, CancellationToken cancellationToken = default)
        {
            try
            {
                using var context = CreateContext();
                
                Guid? assistantId = null;

                assistantId = await OrderTeamFirst(context.Assistants
                    .AsNoTracking()
                    .Where(ScopeFilter(assistantName, teamId)), teamId)
                    .Select(a => a.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (!assistantId.HasValue) return null;

                var starters = await context.AssistantConversationStarters
                    .AsNoTracking()
                    .Where(s => s.AssistantId == assistantId.Value)
                    .OrderBy(s => s.OrderIndex)
                    .Select(s => s.Prompt)
                    .ToListAsync(cancellationToken);

                return starters.Any() ? starters : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets assistant metadata from database (name, updated timestamp) for cache validation.
        /// </summary>
        public static async Task<(DateTime? Updated, Guid? Id)?> GetAssistantMetadata(string assistantName, Guid? teamId = null)
        {
            try
            {
                using var context = CreateContext();

                var assistant = await OrderTeamFirst(context.Assistants
                    .AsNoTracking()
                    .Where(ScopeFilter(assistantName, teamId)), teamId)
                    .Select(a => new { a.Updated, a.Id })
                    .FirstOrDefaultAsync();

                if (assistant != null)
                {
                    return (assistant.Updated, assistant.Id);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the full assistant definition from database and materializes it as AssistantDefinition.
        /// Returns metadata containing the manifest JSON, instructions, and updated timestamp.
        /// </summary>
        public static async Task<AssistantStorageMetadata?> GetAssistant(string assistantName, Guid? teamId = null)
        {
            ApplicationDbContext context;
            try
            {
                context = CreateContext();
            }
            catch (InvalidOperationException ex)
            {
                Logger.LogError(ex, "Database context is not configured for assistant load");
                return null;
            }

            try
            {
                await using (context)
                {
                    var assistantQuery = context.Assistants
                        .AsNoTracking()
                        .AsSplitQuery()
                        .Include(a => a.Model)
                        .Include(a => a.Tools).ThenInclude(t => t.Tool)
                        .Include(a => a.OpenApiSchemas).ThenInclude(s => s.Operations)
                        .Include(a => a.OpenApiSchemas).ThenInclude(s => s.AuthProvider)
                        .Include(a => a.Files)
                        .Include(a => a.SkillMetas)
                        .Include(a => a.ContextOptions)
                        .Include(a => a.ConversationStarters)
                        .Include(a => a.CrewMembers).ThenInclude(m => m.Assistant)
                        .Where(ScopeFilter(assistantName, teamId));
                    var assistant = await OrderTeamFirst(assistantQuery, teamId)
                        .FirstOrDefaultAsync();

                    if (assistant == null) return null;

                    return MaterializeAssistant(assistant);
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to load assistant {AssistantName} from database", LogValueSanitizer.Sanitize(assistantName));
                throw;
            }
        }

        /// <summary>
        /// Resolves a requested reasoning effort against the authoritative model catalog row.
        /// Effort is emitted only when the target model declares that choice. Local thinking
        /// vocabulary (e.g. <c>enabled</c>) must not passthrough to cloud models that declare
        /// no choices or a different set — including under ChatDefaults OverrideAll.
        /// </summary>
        public static async Task<string?> ResolveModelReasoningEffortAsync(
            string? modelId,
            string? reasoningEffort,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(modelId) || string.IsNullOrWhiteSpace(reasoningEffort))
            {
                return null;
            }

            var nowUtc = DateTime.UtcNow;
            if (!ReasoningChoicesCache.TryGet(modelId, nowUtc, out var reasoningChoicesJson))
            {
                using var context = CreateContext();

                reasoningChoicesJson = await context.Models
                    .AsNoTracking()
                    .Where(m => m.ModelId == modelId)
                    .Select(m => m.ReasoningChoicesJson)
                    .FirstOrDefaultAsync(cancellationToken);

                ReasoningChoicesCache.Set(modelId, reasoningChoicesJson, nowUtc);
            }

            return SelectDeclaredReasoningEffort(
                reasoningEffort.Trim(),
                ParseReasoningChoicesJson(reasoningChoicesJson));
        }

        /// <summary>
        /// Returns <paramref name="requested"/> only when it appears in <paramref name="choices"/>.
        /// Empty choices means the model does not accept a reasoning_effort request field.
        /// </summary>
        private static string? SelectDeclaredReasoningEffort(
            string requested,
            IReadOnlyList<string> choices)
        {
            if (choices.Count == 0)
            {
                return null;
            }

            return choices.FirstOrDefault(choice =>
                string.Equals(choice, requested, StringComparison.OrdinalIgnoreCase));
        }

        private static List<string> ParseReasoningChoicesJson(string? reasoningChoicesJson)
        {
            if (string.IsNullOrWhiteSpace(reasoningChoicesJson))
            {
                return [];
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(reasoningChoicesJson);
                return parsed?
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value.Trim())
                    .ToList()
                    ?? [];
            }
            catch
            {
                return [];
            }
        }

        /// <summary>
        /// Materializes a database Assistant entity to AssistantStorageMetadata format.
        /// </summary>
        private static AssistantStorageMetadata MaterializeAssistant(Assistant assistant)
        {
            // Project the guide's persisted reasoning effort into the manifest so it reaches
            // AssistantDefinition and, via ThreadRun's Direct/EmptyParameters fallback, the outgoing
            // request. Without it a guide that references its own model sends no reasoning effort at
            // all, and a model row whose ThinkingControlJson declares a defaultChoice would apply
            // that default on every turn regardless of the guide's selection.
            // Suppressed when an explicit SamplingParametersJson bag already governs parameters.
            var hasSamplingBag = !string.IsNullOrWhiteSpace(assistant.SamplingParametersJson);
            var projectedReasoningEffort = hasSamplingBag
                ? null
                : assistant.ReasoningEffort;

            // Build the manifest JSON
            var manifest = new
            {
                name = assistant.Name,
                description = assistant.Description,
                model = assistant.ModelId ?? assistant.Model?.ModelId,
                reasoning_effort = projectedReasoningEffort,
                invocation_evaluator = assistant.InvocationEvaluator,
                max_tool_calls_per_turn = assistant.MaxToolCallsPerTurn,
                tools = BuildToolsArray(assistant),
                tool_resources = BuildToolResources(assistant),
                skills = BuildSkills(assistant),
                metadata = ParseMetadataJson(assistant.MetadataJson)
            };

            var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions 
            { 
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });

            // Extract crew names for metadata
            Dictionary<string, string>? additionalMetadata = null;
            if (assistant.Kind == AssistantKind.Guide && assistant.CrewMembers.Any())
            {
                var crewNames = assistant.CrewMembers
                    .OrderBy(m => m.DisplayOrder ?? int.MaxValue)
                    .Select(m => m.Assistant?.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToList();

                if (crewNames.Any())
                {
                    additionalMetadata = new Dictionary<string, string>
                    {
                        ["__crew_names__"] = string.Join(",", crewNames)
                    };
                }
            }

            // Build context options
            Dictionary<string, string>? contextOptions = null;
            if (assistant.ContextOptions.Any())
            {
                contextOptions = assistant.ContextOptions.ToDictionary(
                    co => co.Key,
                    co => co.Value ?? string.Empty
                );
            }

            return new AssistantStorageMetadata(
                ManifestJson: manifestJson,
                Instructions: assistant.Instructions,
                ContextOptionsJson: contextOptions != null 
                    ? JsonSerializer.Serialize(contextOptions.Select(kvp => new { key = kvp.Key, value = kvp.Value }))
                    : null,
                Updated: assistant.Updated,
                AdditionalMetadata: additionalMetadata,
                OpenApiSchemas: BuildOpenApiSchemas(assistant),
                VectorStoreFiles: BuildVectorStoreFiles(assistant),
                Id: assistant.Id,
                DomainAuth: BuildDomainAuth(assistant),
                SamplingParametersJson: assistant.SamplingParametersJson
            );
        }

        private static DomainAuth? BuildDomainAuth(Assistant assistant)
        {
            if (!assistant.OpenApiSchemas.Any()) return null;

            var domainAuth = new DomainAuth();

            foreach (var schema in assistant.OpenApiSchemas)
            {
                if (string.IsNullOrWhiteSpace(schema.ApiHost) || schema.AuthProvider == null) continue;

                var host = NormalizeApiAuthority(schema.ApiHost);

                var ap = schema.AuthProvider;
                var cfg = new ActionAuthConfig
                {
                    AuthType = ap.AuthType switch
                    {
                        "service_http" => AuthType.service_http,
                        "service_query" => AuthType.service_query,
                        "oauth" => AuthType.oauth,
                        "azure_oauth" => AuthType.azure_oauth,
                        _ => AuthType.none
                    },
                    // Reuse HeaderKey for both header and query auth (key name semantics)
                    HeaderKey = ap.HeaderName
                };

                if (cfg.AuthType == AuthType.service_http || cfg.AuthType == AuthType.service_query)
                {
                    // Who owns the secret: global guides (OwnerTeamId == null) carry an
                    // environment-variable template resolved at call time; team-owned
                    // guides carry the literal value.
                    if (assistant.OwnerTeamId == null)
                    {
                        cfg.HeaderValueEnvironmentVariable = ap.ValueTemplate;
                    }
                    else
                    {
                        cfg.HeaderValueLiteral = ap.ValueTemplate;
                    }
                }

                domainAuth.HostAuthorizationConfigurations[host] = cfg;
            }

            return domainAuth.HostAuthorizationConfigurations.Count > 0 ? domainAuth : null;
        }

        private static string NormalizeApiAuthority(string apiHost)
        {
            if (string.IsNullOrWhiteSpace(apiHost))
            {
                return apiHost;
            }

            var trimmed = apiHost.Trim();

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absoluteUri))
            {
                if (!string.IsNullOrWhiteSpace(absoluteUri.Authority))
                {
                    return absoluteUri.Authority;
                }
            }

            if (!trimmed.Contains("://", StringComparison.Ordinal) &&
                Uri.TryCreate($"http://{trimmed}", UriKind.Absolute, out var withScheme))
            {
                if (!string.IsNullOrWhiteSpace(withScheme.Authority))
                {
                    return withScheme.Authority;
                }
            }

            return trimmed;
        }

        private static List<SkillDescriptor> BuildSkills(Assistant assistant)
        {
            var skillFiles = assistant.Files.Where(f => f.FolderKind == "Skill").ToList();
            if (skillFiles.Count == 0)
            {
                return [];
            }

            var descriptors = new List<SkillDescriptor>();

            foreach (var group in skillFiles
                         .GroupBy(f => SkillPathSafety.SkillFolderKey(f.RelativePath))
                         .Where(g => g.Key is not null))
            {
                var manifest = group.FirstOrDefault(f =>
                    f.RelativePath.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase)
                    || f.RelativePath.EndsWith("\\SKILL.md", StringComparison.OrdinalIgnoreCase));
                if (manifest?.ContentBytes is null)
                {
                    continue;
                }

                SkillFrontmatter frontmatter;
                SkillTier1Fields tier1;
                try
                {
                    frontmatter = SkillFrontmatter.Parse(
                        Encoding.UTF8.GetString(manifest.ContentBytes));
                    tier1 = SkillTier1Resolver.Resolve(
                        manifest.ContentBytes,
                        assistant.SkillMetas.FirstOrDefault(m =>
                            string.Equals(m.SkillName, frontmatter.Name, StringComparison.OrdinalIgnoreCase)));
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException(
                        $"Failed to parse skill frontmatter at '{manifest.RelativePath}': {ex.Message}",
                        ex);
                }

                if (!tier1.Enabled)
                {
                    continue;
                }

                descriptors.Add(new SkillDescriptor
                {
                    Name = tier1.Name,
                    Description = tier1.Description,
                    FolderPath = group.Key!,
                    Locator = $"skill://{assistant.Id}/{tier1.Name}",
                    RequiresTools = frontmatter.RequiresTools.Count > 0 ? frontmatter.RequiresTools : null,
                    RequiresToolsets = frontmatter.RequiresToolsets.Count > 0 ? frontmatter.RequiresToolsets : null,
                    FallbackForTools = frontmatter.FallbackForTools.Count > 0 ? frontmatter.FallbackForTools : null,
                    FallbackForToolsets = frontmatter.FallbackForToolsets.Count > 0 ? frontmatter.FallbackForToolsets : null,
                    Platforms = frontmatter.Platforms.Count > 0 ? frontmatter.Platforms : null,
                    DisplayOrder = tier1.DisplayOrder,
                    Files = group
                        .Select(f => SkillPathSafety.NormalizePath(f.RelativePath))
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                });
            }

            if (descriptors.Count > MaxSkillsPerAssistant)
            {
                throw new InvalidOperationException(
                    $"Assistant '{assistant.Name}' has {descriptors.Count} enabled skills, " +
                    $"which exceeds the maximum of {MaxSkillsPerAssistant}.");
            }

            return descriptors
                .OrderBy(d => d.DisplayOrder)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<object> BuildToolsArray(Assistant assistant)
        {
            var tools = new List<object>();

            // Add tools from AssistantTool join table
            foreach (var assistantTool in assistant.Tools)
            {
                if (assistantTool.Tool?.ToolType != null)
                {
                    tools.Add(new { type = assistantTool.Tool.ToolType });
                }
            }

            // Add code_interpreter when notebook-executable payload exists (CI files or skill scripts/assets).
            if (assistant.Files.Any(f => f.FolderKind == "CodeInterpreter")
                || SkillNotebookMaterializer.AssistantHasMaterializableSkillPayload(assistant.Files))
            {
                tools.Add(new { type = "code_interpreter" });
            }

            // Add file_search if there are vector store files
            if (assistant.Files.Any(f => f.FolderKind == "VectorStore"))
            {
                tools.Add(new { type = "file_search" });
            }

            return tools;
        }

        private static object? BuildToolResources(Assistant assistant)
        {
            if (!string.IsNullOrWhiteSpace(assistant.ToolResourcesJson))
            {
                try
                {
                    return JsonSerializer.Deserialize<object>(assistant.ToolResourcesJson);
                }
                catch
                {
                    // Invalid JSON, ignore
                }
            }

            // Build tool resources from files if needed
            var vectorStoreFiles = assistant.Files.Where(f => f.FolderKind == "VectorStore").ToList();
            if (vectorStoreFiles.Any())
            {
                var vectorStoreIds = vectorStoreFiles
                    .Select(f => f.VectorStoreName)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct()
                    .ToList();

                if (vectorStoreIds.Any())
                {
                    return new
                    {
                        file_search = new
                        {
                            vector_store_ids = vectorStoreIds
                        }
                    };
                }
            }

            return null;
        }

        private static Dictionary<string, string>? ParseMetadataJson(string? metadataJson)
        {
            if (string.IsNullOrWhiteSpace(metadataJson)) return null;

            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(metadataJson);
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, string>? BuildOpenApiSchemas(Assistant assistant)
        {
            if (!assistant.OpenApiSchemas.Any()) return null;

            var schemas = new Dictionary<string, string>();
            foreach (var schema in assistant.OpenApiSchemas)
            {
                if (!string.IsNullOrWhiteSpace(schema.SpecificationJson))
                {
                    var fileName = $"{schema.ApiHost?.Replace("https://", "").Replace("http://", "").Replace("/", "_") ?? "schema"}.json";
                    schemas[fileName] = schema.SpecificationJson;
                }
            }

            return schemas.Any() ? schemas : null;
        }

        private static Dictionary<string, byte[]>? BuildVectorStoreFiles(Assistant assistant)
        {
            var vectorFiles = assistant.Files.Where(f => f.FolderKind == "VectorStore").ToList();
            if (!vectorFiles.Any()) return null;

            var files = new Dictionary<string, byte[]>();
            foreach (var file in vectorFiles)
            {
                if (file.ContentBytes != null && !string.IsNullOrWhiteSpace(file.VectorStoreName) && !string.IsNullOrWhiteSpace(file.RelativePath))
                {
                    var key = $"{file.VectorStoreName}/{file.RelativePath}";
                    files[key] = file.ContentBytes;
                }
            }

            return files.Any() ? files : null;
        }
    }

    /// <summary>
    /// Represents assistant metadata loaded from database.
    /// </summary>
    public record AssistantStorageMetadata(
        string ManifestJson,
        string? Instructions,
        string? ContextOptionsJson,
        DateTime? Updated,
        Dictionary<string, string>? AdditionalMetadata = null,
        Dictionary<string, string>? OpenApiSchemas = null,
        Dictionary<string, byte[]>? VectorStoreFiles = null,
        Guid? Id = null,
        DomainAuth? DomainAuth = null,
        string? SamplingParametersJson = null
    );
}

