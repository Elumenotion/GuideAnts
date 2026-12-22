using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using AntRunner.Chat;
using System.Text.Json;

namespace GuideAntsApi.Services.Conversations;

public class ConversationManager : IConversationManager
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ConversationManager> _logger;
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public ConversationManager(
        IServiceScopeFactory scopeFactory,
        IMemoryCache cache,
        ILogger<ConversationManager> logger)
    {
        _scopeFactory = scopeFactory;
        _cache = cache;
        _logger = logger;
    }

    public async Task SaveConversationAsync(AntRunner.Chat.Conversation conversation)
    {
        // Note: In the enhanced architecture, conversation state is primarily maintained
        // in the database through turns and messages. This method could be used for
        // caching or serialization purposes if needed.
        
        _logger.LogInformation("Conversation save requested - state managed through database");
        await Task.CompletedTask;
    }

    public async Task<ConversationStateDto> GetCurrentStateAsync(Guid conversationId)
    {
        var cacheKey = $"conversation:{conversationId}:state";
        
        if (_cache.TryGetValue(cacheKey, out ConversationStateDto? cachedState) && cachedState != null)
        {
            return cachedState;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var currentState = await db.ConversationCurrentState
            .Where(c => c.Id == conversationId)
            .FirstOrDefaultAsync();

        ConversationStateDto dto;
        if (currentState == null)
        {
            // In-memory test databases and some providers do not materialize the keyless
            // ConversationCurrentState view; compute the same shape from base tables.
            var computed = await TryGetStateFromBaseTablesAsync(db, conversationId);
            if (computed == null)
            {
                throw new KeyNotFoundException($"Conversation not found: {conversationId}");
            }
            dto = computed;
        }
        else
        {
            dto = new ConversationStateDto
            {
                ConversationId = currentState.Id,
                CurrentAssistantName = currentState.CurrentAssistantName,
                CurrentModelDeploymentId = currentState.CurrentModelDeploymentId,
                LastInstructions = currentState.LastInstructions,
                LastActivity = currentState.LastActivity,
                CurrentTurnIndex = currentState.CurrentTurnIndex ?? 0,
                LastTurnFilesCreated = ParseFilePaths(currentState.LastTurnFilesCreated),
                LastTurnFilesModified = ParseFilePaths(currentState.LastTurnFilesModified)
            };
        }

        // Cache for 5 minutes with size (required when SizeLimit is set)
        _cache.Set(cacheKey, dto, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
            Size = 1
        });

        return dto;
    }

    public async Task<string> GetCurrentAssistantAsync(Guid conversationId)
    {
        var cacheKey = $"conversation:{conversationId}:current-assistant";
        
        if (_cache.TryGetValue(cacheKey, out string? cachedAssistant) && cachedAssistant != null)
        {
            return cachedAssistant;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var assistant = await db.ConversationTurns
            .Where(t => t.NotebookConversationId == conversationId)
            .OrderByDescending(t => t.TurnIndex)
            .Select(t => t.AssistantName)
            .FirstOrDefaultAsync();

        if (assistant == null)
        {
            // Default assistant if no turns exist
            assistant = "assistant";
        }

        // Cache for 5 minutes with size (required when SizeLimit is set)
        _cache.Set(cacheKey, assistant, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
            Size = 1
        });

        return assistant;
    }

    public async Task<string> GetCurrentModelAsync(Guid conversationId)
    {
        var state = await GetCurrentStateAsync(conversationId);
        return state.CurrentModelDeploymentId ?? string.Empty;
    }

    public void InvalidateCache(Guid conversationId)
    {
        var keys = new[]
        {
            $"conversation:{conversationId}:state",
            $"conversation:{conversationId}:current-assistant",
            $"conversation:{conversationId}:current-model"
        };

        foreach (var key in keys)
        {
            _cache.Remove(key);
        }

        _logger.LogDebug("Invalidated cache for conversation {ConversationId}", conversationId);
    }

    private async Task<ConversationStateDto?> TryGetStateFromBaseTablesAsync(
        ApplicationDbContext db,
        Guid conversationId)
    {
        var exists = await db.NotebookConversations
            .AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Select(c => c.Id)
            .FirstOrDefaultAsync();
        if (exists == Guid.Empty)
        {
            return null;
        }

        var lastTurn = await db.ConversationTurns
            .AsNoTracking()
            .Where(t => t.NotebookConversationId == conversationId)
            .OrderByDescending(t => t.TurnIndex)
            .FirstOrDefaultAsync();

        return new ConversationStateDto
        {
            ConversationId = exists,
            CurrentAssistantName = lastTurn?.AssistantName,
            CurrentModelDeploymentId = lastTurn?.ModelDeploymentId,
            LastInstructions = lastTurn?.Instructions,
            LastActivity = lastTurn?.Created,
            CurrentTurnIndex = lastTurn?.TurnIndex ?? 0,
            LastTurnFilesCreated = lastTurn is null
                ? null
                : ParseFilePaths(lastTurn.FilesCreated),
            LastTurnFilesModified = lastTurn is null
                ? null
                : ParseFilePaths(lastTurn.FilesModified)
        };
    }

    private static List<string>? ParseFilePaths(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, _jsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

}
