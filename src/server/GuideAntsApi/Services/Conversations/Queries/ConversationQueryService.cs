using AntRunner.Chat.Abstractions;
using GuideAntsApi.DataModel;
using GuideAntsApi.Models.Conversations;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Conversations.Mapping;
using GuideAntsApi.Services.Team;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using GuideAntsApi.BackgroundJobs.Services.Search;
using DataModelChatRole = GuideAntsApi.DataModel.Models.ChatRole;

namespace GuideAntsApi.Services.Conversations.Queries;

public class ConversationQueryService : IConversationQueryService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public ConversationQueryService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<ConversationDto?> GetConversationByIdAsync(Guid conversationId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var conv = await db.NotebookConversations
            .Include(c => c.Notebook)
            .Include(c => c.Messages)
                .ThenInclude(m => m.EditHistory)
            .Include(c => c.Messages)
                .ThenInclude(m => m.User)
            .Include(c => c.Messages)
                .ThenInclude(m => m.LastEditedByUser)
            .Include(c => c.Messages)
                .ThenInclude(m => m.Attachments)
                    .ThenInclude(a => a.NotebookFile)
            .FirstOrDefaultAsync(c => c.Id == conversationId);

        if (conv == null) return null;

        return ConversationMessageMapper.ToConversationDto(conv);
    }

    public async Task<NotebookConversationWithMessagesDto?> GetConversationWithMessagesAsync(Guid conversationId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var projectId = await db.NotebookConversations
            .Where(c => c.Id == conversationId)
            .Select(c => c.Notebook.ProjectId)
            .FirstOrDefaultAsync();

        if (projectId == Guid.Empty) return null;

        if (db.Database.IsSqlServer())
        {
            // Use READ UNCOMMITTED for this read-only query — prevents blocking by retention cleanup
            // lock escalation on NotebookConversationMessages/ConversationTurns tables.
            // SQL Server only: Postgres readers never wait for writers (and it has no dirty reads).
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
        }

        var conversationData = await db.NotebookConversations
            .Where(c => c.Id == conversationId)
            .AsSingleQuery()
            .Select(c => new
            {
                c.Id,
                c.Title,
                c.Created,
                AssistantName = c.Turns.OrderByDescending(t => t.TurnIndex).FirstOrDefault() != null
                    ? c.Turns.OrderByDescending(t => t.TurnIndex).FirstOrDefault()!.AssistantName
                    : c.Messages.Where(m => m.Role == DataModelChatRole.Assistant).OrderByDescending(m => m.Created).FirstOrDefault() != null
                        ? c.Messages.Where(m => m.Role == DataModelChatRole.Assistant).OrderByDescending(m => m.Created).FirstOrDefault()!.AssistantName
                        : null,
                LastActivity = c.Messages.Any() ? c.Messages.Max(m => m.Created) : c.Created,
                Messages = c.Messages.Where(m => m.IsStreaming != true && !m.IsSynthetic).OrderBy(m => m.TurnIndex).ThenBy(m => m.MessageSequence)
                    .Select(m => new
                    {
                        m.Id,
                        m.Role,
                        m.Content,
                        UserId = m.UserId ?? m.LastEditedByUserId,
                        UserName = m.UserId.HasValue
                            ? (m.User != null ? m.User.Name : null)
                            : (m.LastEditedByUser != null ? m.LastEditedByUser.Name : null),
                        UserEmail = m.UserId.HasValue
                            ? (m.User != null ? m.User.Email : null)
                            : (m.LastEditedByUser != null ? m.LastEditedByUser.Email : null),
                        m.AssistantName,
                        m.IsEdited,
                        m.LastEditedAt,
                        m.Created,
                        OriginalContent = m.EditHistory != null ? m.EditHistory.OriginalContent : null,
                        m.ToolCalls,
                        m.ThinkingBlocksJson,
                        m.ToolCallId,
                        m.FunctionName,
                        m.MessageContentType,
                        m.TurnIndex,
                        m.MessageSequence,
                        Attachments = m.Attachments.OrderBy(a => a.OrderIndex)
                            .Select(a => new
                            {
                                a.NotebookFileId,
                                a.RelativePath,
                                UploadType = a.UploadType,
                                NotebookFileRelativePath = a.NotebookFile != null ? a.NotebookFile.RelativePath : null,
                                FileSize = a.NotebookFile != null ? a.NotebookFile.FileSize : 0,
                                a.Type
                            }).ToList()
                    }).ToList(),
                Turns = c.Turns.Select(t => new
                {
                    t.Id,
                    t.TurnIndex,
                    t.Status,
                    t.TerminationCode,
                    t.TerminalizedAt,
                    t.FilesCreated,
                    t.FilesModified
                }).ToList()
            })
            .FirstOrDefaultAsync();

        if (conversationData == null)
            return null;

        var turnFilesCreated = new Dictionary<int, List<string>>();
        var turnFilesModified = new Dictionary<int, List<string>>();
        foreach (var turn in conversationData.Turns)
        {
            if (!string.IsNullOrEmpty(turn.FilesCreated))
            {
                try
                {
                    var files = JsonSerializer.Deserialize<List<string>>(turn.FilesCreated, JsonOptions);
                    if (files != null && files.Count > 0)
                        turnFilesCreated[turn.TurnIndex] = files;
                }
                catch { /* ignore parse errors */ }
            }
            if (!string.IsNullOrEmpty(turn.FilesModified))
            {
                try
                {
                    var files = JsonSerializer.Deserialize<List<string>>(turn.FilesModified, JsonOptions);
                    if (files != null && files.Count > 0)
                        turnFilesModified[turn.TurnIndex] = files;
                }
                catch { /* ignore parse errors */ }
            }
        }

        var lastAssistantMessagePerTurn = conversationData.Messages
            .Where(m => m.Role == DataModelChatRole.Assistant)
            .GroupBy(m => m.TurnIndex)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.MessageSequence).First().Id);

        var messageDtos = new List<MessageDto>();
        foreach (var msg in conversationData.Messages)
        {
            messageDtos.AddRange(ConversationMessageMapper.BuildThinkingMessageDtos(
                msg.Id,
                msg.Role,
                msg.AssistantName,
                msg.Created,
                msg.ThinkingBlocksJson,
                msg.TurnIndex));

            IReadOnlyList<ToolCallDto>? toolCalls = null;
            if (!string.IsNullOrEmpty(msg.ToolCalls))
            {
                try
                {
                    var openAiToolCalls = JsonSerializer.Deserialize<List<ChatToolCall>>(msg.ToolCalls, JsonOptions);
                    if (openAiToolCalls != null)
                    {
                        toolCalls = openAiToolCalls.Select(tc => new ToolCallDto(
                            tc.Id,
                            tc.Type.ToString(),
                            new ToolCallFunctionDto(
                                tc.Function.Name,
                                tc.Function.Arguments.ToString()
                            )
                        )).ToList();
                    }
                }
                catch { /* leave toolCalls null */ }
            }

            var attachments = msg.Attachments
                .Select(a => MessageAttachmentProjector.ToAttachedFileDto(
                    a.NotebookFileId,
                    a.RelativePath,
                    a.NotebookFileRelativePath,
                    a.UploadType,
                    a.FileSize,
                    a.Type))
                .ToList();

            var isLastAssistantInTurn = lastAssistantMessagePerTurn.TryGetValue(msg.TurnIndex, out var lastAssistantId)
                && lastAssistantId == msg.Id;

            List<string>? filesCreated = null;
            List<string>? filesModified = null;
            if (isLastAssistantInTurn)
            {
                turnFilesCreated.TryGetValue(msg.TurnIndex, out filesCreated);
                turnFilesModified.TryGetValue(msg.TurnIndex, out filesModified);
            }

            var hasToolCalls = toolCalls != null && toolCalls.Count > 0;
            var hasTurnFiles = (filesCreated?.Count > 0) || (filesModified?.Count > 0);
            if (!ConversationMessageMapper.HasVisibleAssistantBody(msg.Role, msg.Content, hasToolCalls, attachments.Count)
                && !hasTurnFiles)
            {
                continue;
            }

            messageDtos.Add(new MessageDto(
                msg.Id,
                msg.Role,
                msg.Content,
                msg.UserId,
                msg.AssistantName,
                msg.IsEdited,
                msg.LastEditedAt,
                msg.Created,
                msg.OriginalContent,
                toolCalls,
                msg.ToolCallId,
                msg.FunctionName,
                attachments,
                msg.MessageContentType,
                null,
                msg.TurnIndex,
                filesCreated,
                filesModified,
                msg.UserName,
                msg.UserEmail
            ));
        }

        var filteredMessageDtos = ConversationMessageMapper.FilterDuplicateAssistantMessages(
            messageDtos,
            m => m.Role,
            m => m.TurnIndex ?? 0,
            m => m.Content,
            m => m.ToolCalls != null && m.ToolCalls.Count > 0
        );

        var activeStreamingTurn = conversationData.Turns
            .Where(t =>
                string.Equals(t.Status, "streaming", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.Status, "pending_client_tool", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.TurnIndex)
            .FirstOrDefault();
        ConversationTurnStatusDto? activeTurn = activeStreamingTurn == null
            ? null
            : new ConversationTurnStatusDto(
                activeStreamingTurn.Id,
                activeStreamingTurn.TurnIndex,
                activeStreamingTurn.Status,
                activeStreamingTurn.TerminationCode,
                activeStreamingTurn.TerminalizedAt);

        ConversationLockStatusDto? lockStatus = null;
        var activeLock = await db.ConversationLocks
            .AsNoTracking()
            .Where(l => l.ConversationId == conversationId && l.ExpiresAt > DateTime.UtcNow)
            .FirstOrDefaultAsync();
        if (activeLock != null)
        {
            lockStatus = new ConversationLockStatusDto(activeLock.LockedByUserName, activeLock.LockedAt);
        }

        ConversationStreamingPreviewDto? streamingPreview = null;
        if (activeStreamingTurn != null)
        {
            var streamingStub = await db.NotebookConversationMessages
                .AsNoTracking()
                .Where(m => m.NotebookConversationId == conversationId
                    && m.TurnIndex == activeStreamingTurn.TurnIndex
                    && m.IsStreaming == true
                    && m.Role == DataModelChatRole.Assistant)
                .OrderByDescending(m => m.MessageSequence)
                .FirstOrDefaultAsync();
            if (streamingStub != null)
            {
                streamingPreview = new ConversationStreamingPreviewDto(
                    streamingStub.Id,
                    streamingStub.Content,
                    streamingStub.ToolCalls,
                    streamingStub.TurnIndex);
            }
        }

        return new NotebookConversationWithMessagesDto(
            conversationData.Id,
            conversationData.Title ?? "Untitled",
            conversationData.AssistantName,
            conversationData.Created,
            conversationData.LastActivity,
            filteredMessageDtos,
            activeTurn,
            lockStatus,
            streamingPreview
        );
    }

    public async Task<IReadOnlyList<NotebookConversationListDto>> GetListAsync(Guid notebookId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var projectId = await db.Notebooks
            .Where(n => n.Id == notebookId)
            .Select(n => n.ProjectId)
            .FirstOrDefaultAsync();

        if (projectId == Guid.Empty) return [];

        if (db.Database.IsSqlServer())
        {
            // Use READ UNCOMMITTED — this read-only list must not be blocked by retention cleanup
            // locks on NotebookConversations or UsageEvents for this notebook.
            // SQL Server only: Postgres readers never wait for writers (and it has no dirty reads).
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
        }

        var convs = await db.NotebookConversations
            .Where(c => c.NotebookId == notebookId)
            .Select(c => new
            {
                c.Id,
                c.Title,
                c.Created,
                LastActivity = db.UsageEvents
                    .Where(e => e.ConversationId == c.Id)
                    .Max(e => (DateTime?)e.Created) ?? c.Created
            })
            .OrderByDescending(c => c.LastActivity)
            .Select(c => new NotebookConversationListDto(c.Id, c.Title, c.Created, c.LastActivity))
            .ToListAsync();
        return convs;
    }

    public async Task<PagedUserConversationsDto> GetUserConversationsAsync(UserConversationsQuery query)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var currentUserService = scope.ServiceProvider.GetRequiredService<ICurrentUserService>();
        var currentUser = await currentUserService.GetCurrentUserAsync().ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Authenticated user is required.");

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Max(1, Math.Min(100, query.PageSize));
        var searchTerm = query.Search?.Trim();
        var sortBy = query.SortBy?.ToLower() ?? "date";
        var sortOrder = query.SortOrder?.ToLower() ?? "desc";

        var userConversationIds = db.NotebookConversationMessages
            .Where(m => m.UserId == currentUser.UserId)
            .Select(m => m.NotebookConversationId)
            .Distinct();

        // Project gate: a user only sees conversations of projects they belong
        // to (ProjectUserRoles), even when they authored messages there. Losing
        // project access must not leave the conversations readable here while
        // the project's files 404.
        var accessibleProjectIds = db.ProjectUserRoles
            .Where(r => r.UserId == currentUser.UserId)
            .Select(r => r.ProjectId)
            .Distinct();

        var queryable = db.NotebookConversations
            .Where(c => userConversationIds.Contains(c.Id)
                        && accessibleProjectIds.Contains(c.Notebook.ProjectId)
                        && !c.Notebook.Project.Deleted
                        && !c.Notebook.Project.IsSystemProject)
            .Select(c => new
            {
                c.Id,
                c.Title,
                NotebookId = c.NotebookId,
                NotebookTitle = c.Notebook.Title,
                ProjectId = c.Notebook.ProjectId,
                ProjectTitle = c.Notebook.Project.Title,
                TeamName = c.Notebook.Project.Team != null ? c.Notebook.Project.Team.Name : null,
                c.Created,
                LastActivity = db.NotebookConversationMessages
                    .Where(m => m.NotebookConversationId == c.Id)
                    .Max(m => (DateTime?)m.Created) ?? c.Created
            });

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var searchLower = searchTerm.ToLower();
            queryable = queryable.Where(c =>
                c.Title.ToLower().Contains(searchLower) ||
                c.NotebookTitle.ToLower().Contains(searchLower) ||
                c.ProjectTitle.ToLower().Contains(searchLower)
            );
        }

        queryable = sortBy switch
        {
            "project" => sortOrder == "asc"
                ? queryable.OrderBy(c => c.ProjectTitle).ThenByDescending(c => c.LastActivity)
                : queryable.OrderByDescending(c => c.ProjectTitle).ThenByDescending(c => c.LastActivity),
            "notebook" => sortOrder == "asc"
                ? queryable.OrderBy(c => c.NotebookTitle).ThenByDescending(c => c.LastActivity)
                : queryable.OrderByDescending(c => c.NotebookTitle).ThenByDescending(c => c.LastActivity),
            _ => sortOrder == "asc"
                ? queryable.OrderBy(c => c.LastActivity)
                : queryable.OrderByDescending(c => c.LastActivity)
        };

        var totalCount = await queryable.CountAsync();

        var items = await queryable
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new UserConversationDto(
                c.Id,
                c.Title,
                c.NotebookId,
                c.NotebookTitle,
                c.ProjectId,
                c.ProjectTitle,
                c.Created,
                c.LastActivity,
                c.TeamName
            ))
            .ToListAsync();

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        return new PagedUserConversationsDto(
            Items: items,
            TotalCount: totalCount,
            Page: page,
            PageSize: pageSize,
            TotalPages: totalPages
        );
    }

    /// <summary>
    /// Full-text search over conversation titles and user-visible message content
    /// (synthetic run-loop rows excluded), scoped to global, project or notebook.
    /// Weight = number of full-text matches (title tokens + message rows); ordered by
    /// LastActivity desc, then weight desc.
    /// </summary>
    public async Task<IReadOnlyList<ConversationSearchResultDto>> SearchConversationsAsync(ConversationSearchQuery query)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var searchTerm = query.Search?.Trim();
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            return Array.Empty<ConversationSearchResultDto>();
        }

        if (query.Scope == ConversationSearchScope.Project && query.ProjectId is null)
        {
            throw new ArgumentException("ProjectId is required for project-scoped search.", nameof(query));
        }
        if (query.Scope == ConversationSearchScope.Notebook && query.NotebookId is null)
        {
            throw new ArgumentException("NotebookId is required for notebook-scoped search.", nameof(query));
        }

        var maxResults = Math.Max(1, Math.Min(100, query.MaxResults));

        // Project gate: the caller may only search conversations of projects
        // they belong to (ProjectUserRoles). Without this join a user who lost
        // project access could still find and open that project's conversations
        // while its files 404. Deleted and system projects are always excluded.
        var currentUserService = scope.ServiceProvider.GetRequiredService<ICurrentUserService>();
        var currentUser = await currentUserService.GetCurrentUserAsync().ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Authenticated user is required.");

        var accessibleProjectIds = db.ProjectUserRoles
            .Where(r => r.UserId == currentUser.UserId)
            .Select(r => r.ProjectId)
            .Distinct()
            .ToList();

        if (query.Scope == ConversationSearchScope.Project && query.ProjectId is not null
            && !accessibleProjectIds.Contains(query.ProjectId.Value))
        {
            throw new NotFoundException($"Project {query.ProjectId.Value} was not found.");
        }

        if (query.Scope == ConversationSearchScope.Notebook && query.NotebookId is not null)
        {
            var notebookProjectId = await db.Notebooks
                .AsNoTracking()
                .Where(n => n.Id == query.NotebookId.Value)
                .Select(n => (Guid?)n.ProjectId)
                .SingleOrDefaultAsync()
                .ConfigureAwait(false);

            if (notebookProjectId is null || !accessibleProjectIds.Contains(notebookProjectId.Value))
            {
                throw new NotFoundException($"Notebook {query.NotebookId.Value} was not found.");
            }
        }
        var scopeClause = query.Scope switch
        {
            ConversationSearchScope.Project => " AND p.\"Id\" = {0}",
            ConversationSearchScope.Notebook => " AND nb.\"Id\" = {0}",
            _ => string.Empty
        };

        if (db.Database.IsSqlServer())
        {
            return await SearchSqlServerAsync(db, currentUser.UserId, searchTerm, query.Scope, query.ProjectId, query.NotebookId, maxResults, accessibleProjectIds);
        }

        return await SearchPostgresAsync(db, currentUser.UserId, searchTerm, query.Scope, query.ProjectId, query.NotebookId, maxResults, accessibleProjectIds);
    }

    private static async Task<IReadOnlyList<ConversationSearchResultDto>> SearchSqlServerAsync(
        ApplicationDbContext db,
        Guid userId,
        string searchTerm,
        ConversationSearchScope scope,
        Guid? projectId,
        Guid? notebookId,
        int maxResults,
        IReadOnlyCollection<Guid> accessibleProjectIds)
    {
        // Phrase match (double-quoted term) against the full-text index on
        // NotebookConversationMessages.Content, plus a LIKE match on the conversation title.
        // Weight = matching message rows + 1 when the title matches.
        // The CONTAINS search condition is built in C# (double the quotes inside the
        // phrase) and passed as a parameter, so user input never enters the SQL text.
        var phrase = searchTerm.Replace("\"", "\"\"");
        var ftQuery = "\"" + phrase + "\"";

        var scopeJoin = scope switch
        {
            ConversationSearchScope.Project => " AND p.\"Id\" = @scopeId",
            ConversationSearchScope.Notebook => " AND nb.\"Id\" = @scopeId",
            _ => string.Empty
        };
        var scopeParam = scope switch
        {
            ConversationSearchScope.Project => projectId!.Value,
            ConversationSearchScope.Notebook => notebookId!.Value,
            _ => (Guid?)null
        };

        var sql = $"""
            WITH matches AS (
                SELECT c."Id" AS ConversationId,
                       COUNT(m."Id") AS MessageHits
                FROM NotebookConversations c
                JOIN Notebooks nb ON nb."Id" = c."NotebookId"
                JOIN Projects p ON p."Id" = nb."ProjectId"
                JOIN ProjectUserRoles pur ON pur."ProjectId" = p."Id" AND pur."UserId" = @userId
                LEFT JOIN NotebookConversationMessages m
                       ON m."NotebookConversationId" = c."Id"
                      AND m."IsSynthetic" = 0
                      AND CONTAINS(m."Content", @ftQuery)
                WHERE p."Deleted" = 0 AND p."IsSystemProject" = 0{scopeJoin}
                GROUP BY c."Id"
            )
            SELECT TOP (@maxResults)
                   c."Id" AS ConversationId,
                   c."Title" AS Title,
                   p."Id" AS ProjectId,
                   nb."Id" AS NotebookId,
                   COALESCE((SELECT MAX(m2."Created") FROM NotebookConversationMessages m2
                             WHERE m2."NotebookConversationId" = c."Id"), c."Created") AS LastActivity,
                   CAST(matches.MessageHits AS INT)
                     + CASE WHEN c."Title" LIKE @like THEN 1 ELSE 0 END AS Weight
            FROM NotebookConversations c
            JOIN matches ON matches.ConversationId = c."Id"
            JOIN Notebooks nb ON nb."Id" = c."NotebookId"
            JOIN Projects p ON p."Id" = nb."ProjectId"
            WHERE (matches.MessageHits > 0 OR c."Title" LIKE @like){scopeJoin}
            ORDER BY 5 DESC, 6 DESC, 1 ASC
            """;

        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.Add(new Microsoft.Data.SqlClient.SqlParameter("@maxResults", System.Data.SqlDbType.Int) { Value = maxResults });
            command.Parameters.Add(new Microsoft.Data.SqlClient.SqlParameter("@ftQuery", System.Data.SqlDbType.NVarChar) { Value = ftQuery });
            command.Parameters.Add(new Microsoft.Data.SqlClient.SqlParameter("@like", System.Data.SqlDbType.NVarChar) { Value = $"%{searchTerm}%" });
            command.Parameters.Add(new Microsoft.Data.SqlClient.SqlParameter("@userId", System.Data.SqlDbType.UniqueIdentifier) { Value = userId });
            if (scopeParam is not null)
            {
                command.Parameters.Add(new Microsoft.Data.SqlClient.SqlParameter("@scopeId", System.Data.SqlDbType.UniqueIdentifier) { Value = scopeParam.Value });
            }

            var results = new List<ConversationSearchResultDto>();
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var id = reader.GetGuid(0);
                results.Add(new ConversationSearchResultDto(
                    id,
                    reader.GetString(1),
                    reader.GetDateTime(4),
                    reader.GetInt32(5),
                    BuildConversationUrl(reader.GetGuid(2), reader.GetGuid(3), id)));
            }
            return results;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<IReadOnlyList<ConversationSearchResultDto>> SearchPostgresAsync(
        ApplicationDbContext db,
        Guid userId,
        string searchTerm,
        ConversationSearchScope scope,
        Guid? projectId,
        Guid? notebookId,
        int maxResults,
        IReadOnlyCollection<Guid> accessibleProjectIds)
    {
        // Mirrors the SQL Server path: phrase match against the tsvector index on
        // NotebookConversationMessages."ContentTsv" plus a LIKE match on the title.
        var scopeJoin = scope switch
        {
            ConversationSearchScope.Project => " AND p.\"Id\" = @scopeId",
            ConversationSearchScope.Notebook => " AND nb.\"Id\" = @scopeId",
            _ => string.Empty
        };
        var scopeParam = scope switch
        {
            ConversationSearchScope.Project => projectId!.Value,
            ConversationSearchScope.Notebook => notebookId!.Value,
            _ => (Guid?)null
        };

        var sql = $"""
            WITH q AS (
                SELECT {PostgresFullText.NormalizeFunction}(@query) AS norm
            ),
            matches AS (
                SELECT c."Id" AS "ConversationId",
                       COUNT(m."Id") AS "MessageHits"
                FROM "NotebookConversations" c
                JOIN "Notebooks" nb ON nb."Id" = c."NotebookId"
                JOIN "Projects" p ON p."Id" = nb."ProjectId"
                JOIN "ProjectUserRoles" pur ON pur."ProjectId" = p."Id" AND pur."UserId" = @userId
                CROSS JOIN q
                LEFT JOIN "NotebookConversationMessages" m
                       ON m."NotebookConversationId" = c."Id"
                      AND m."IsSynthetic" = false
                      AND m."ContentTsv" @@ phraseto_tsquery('{PostgresFullText.Config}', q.norm)
                WHERE p."Deleted" = false AND p."IsSystemProject" = false{scopeJoin}
                GROUP BY c."Id"
            )
            SELECT c."Id" AS "ConversationId",
                   c."Title" AS "Title",
                   p."Id" AS "ProjectId",
                   nb."Id" AS "NotebookId",
                   COALESCE((SELECT MAX(m2."Created") FROM "NotebookConversationMessages" m2
                             WHERE m2."NotebookConversationId" = c."Id"), c."Created") AS "LastActivity",
                   CAST(matches."MessageHits" AS INT)
                     + CASE WHEN c."Title" LIKE @like THEN 1 ELSE 0 END AS "Weight"
            FROM "NotebookConversations" c
            JOIN matches ON matches."ConversationId" = c."Id"
            JOIN "Notebooks" nb ON nb."Id" = c."NotebookId"
            JOIN "Projects" p ON p."Id" = nb."ProjectId"
            WHERE (matches."MessageHits" > 0 OR c."Title" LIKE @like){scopeJoin}
            ORDER BY 5 DESC, 6 DESC, 1 ASC
            LIMIT @maxResults
            """;

        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameter(command, "query", searchTerm);
            AddParameter(command, "like", $"%{searchTerm}%");
            AddParameter(command, "maxResults", maxResults);
            AddParameter(command, "userId", userId);
            if (scopeParam is not null)
            {
                AddParameter(command, "scopeId", scopeParam.Value);
            }

            var results = new List<ConversationSearchResultDto>();
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var id = reader.GetGuid(0);
                results.Add(new ConversationSearchResultDto(
                    id,
                    reader.GetString(1),
                    reader.GetDateTime(4),
                    reader.GetInt32(5),
                    BuildConversationUrl(reader.GetGuid(2), reader.GetGuid(3), id)));
            }
            return results;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name.StartsWith('@') ? name : "@" + name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string BuildConversationUrl(Guid projectId, Guid notebookId, Guid conversationId) =>
        $"/projects/{projectId}/notebooks/{notebookId}?conversation={conversationId}";
}
