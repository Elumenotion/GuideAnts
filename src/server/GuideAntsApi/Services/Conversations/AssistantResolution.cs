using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Conversations;

/// <summary>
/// Single definition of "which assistant does this name refer to": active
/// assistants only, team row first (when a team is known), then the global
/// row. A row owned by a different team never matches. IsGlobal is not
/// consulted (D9). Used by both the send endpoint's runtime preflight and
/// the conversation stream setup so the two can never disagree.
/// </summary>
public static class AssistantResolution
{
    public static Task<Guid?> ResolveActiveAssistantIdAsync(
        ApplicationDbContext db,
        string assistantName,
        Guid? teamId = null,
        CancellationToken ct = default)
    {
        if (teamId.HasValue && teamId.Value != Guid.Empty)
        {
            return db.Assistants
                .Where(a => a.Name == assistantName && a.IsActive
                    && (a.OwnerTeamId == teamId.Value || a.OwnerTeamId == null))
                .OrderBy(a => a.OwnerTeamId == null)
                .Select(a => (Guid?)a.Id)
                .FirstOrDefaultAsync(ct);
        }

        return db.Assistants
            .Where(a => a.Name == assistantName && a.IsActive && a.OwnerTeamId == null)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(ct);
    }
}
