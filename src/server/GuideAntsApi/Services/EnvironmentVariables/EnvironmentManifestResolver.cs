using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.EnvironmentVariables;

/// <summary>
/// Single source of truth for the ordered environment manifests handed to
/// <see cref="EnvironmentVariableConfigSerializer.DeserializeForExecution"/>.
///
/// Precedence (later manifest overrides earlier, per variable name):
///   1. Guide default environment  - Assistant.DefaultEnvironmentConfigJson
///      (applies to every project; seeded once, inherited by default)
///   2. Team environment for the guide's team  - TeamAssistantEnvironment (guide, team)
///      (shared by every project in the team; a team row only exists when the team
///      layer was set or seeded by the R9 migration backfill)
///   3. Project environment for the guide  - ProjectAssistantEnvironment (guide, project)
///   4. Project environments for crew members, in GuideMember.DisplayOrder
///
/// Callers that previously built this order inline now use
/// <see cref="ResolveAsync"/> so the layering rule lives in exactly one place.
/// </summary>
public static class EnvironmentManifestResolver
{
    public static async Task<string?[]> ResolveAsync(
        ApplicationDbContext db,
        Guid projectId,
        Guid guideScopeId,
        CancellationToken cancellationToken)
    {
        var crewIds = await db.GuideMembers
            .AsNoTracking()
            .Where(member => member.GuideId == guideScopeId)
            .OrderBy(member => member.DisplayOrder ?? int.MaxValue)
            .ThenBy(member => member.Assistant.Name)
            .Select(member => member.AssistantId)
            .ToListAsync(cancellationToken);

        crewIds.Insert(0, guideScopeId);

        var teamId = await db.Projects
            .AsNoTracking()
            .Where(project => project.Id == projectId)
            .Select(project => (Guid?)project.TeamId)
            .FirstOrDefaultAsync(cancellationToken);

        var teamManifestByAssistantId = new Dictionary<Guid, string?>();
        if (teamId is not null)
        {
            var teamManifests = await db.TeamAssistantEnvironments
                .AsNoTracking()
                .Where(environment => environment.TeamId == teamId
                    && crewIds.Contains(environment.AssistantId))
                .Select(environment => new
                {
                    environment.AssistantId,
                    environment.EnvironmentConfigJson
                })
                .ToListAsync(cancellationToken);

            teamManifestByAssistantId = teamManifests
                .ToDictionary(environment => environment.AssistantId, environment => environment.EnvironmentConfigJson);
        }

        var projectManifests = await db.ProjectAssistantEnvironments
            .AsNoTracking()
            .Where(environment => environment.ProjectId == projectId
                && crewIds.Contains(environment.AssistantId))
            .Select(environment => new
            {
                environment.AssistantId,
                environment.EnvironmentConfigJson
            })
            .ToListAsync(cancellationToken);

        var manifestByAssistantId = projectManifests
            .ToDictionary(environment => environment.AssistantId, environment => environment.EnvironmentConfigJson);

        var ordered = crewIds
            .Select(assistantId => new[]
            {
                teamManifestByAssistantId.TryGetValue(assistantId, out var teamManifest) ? teamManifest : null,
                manifestByAssistantId.TryGetValue(assistantId, out var projectManifest) ? projectManifest : null,
            })
            .SelectMany(pair => pair)
            .Where(manifest => !string.IsNullOrWhiteSpace(manifest))
            .ToList();

        var defaultManifest = await db.Assistants
            .AsNoTracking()
            .Where(a => a.Id == guideScopeId)
            .Select(a => a.DefaultEnvironmentConfigJson)
            .FirstOrDefaultAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(defaultManifest))
        {
            ordered.Insert(0, defaultManifest);
        }

        return ordered.ToArray();
    }
}
