using GuideAntsApi.Models.Guides;

namespace GuideAntsApi.Services.Skills;

/// <summary>
/// Re-materializes a skill's scripts/ and assets/ payload into the notebooks that already use it.
/// SKILL.md and references/ are live-read from the guide's rows at call time, so they need no
/// push. Existence-scoped: notebooks bound to a guide without the skill, and notebooks with no
/// guide, are never written to. Crew payloads are out of scope (R8): only the guide's own rows
/// are read.
/// </summary>
public interface ISkillNotebookSyncService
{
    /// <summary>Global surface (R5): every notebook bound to a guide that has this skill.
    /// When teamId is set, only guides owned by that team are in scope.</summary>
    Task<SkillPushToNotebooksResultDto> PushSkillToNotebooksAsync(
        string skillName,
        Guid? teamId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Guide builder (R6): the notebooks bound to this one guide, independent of the
    /// global surface. Zero targets is returned as an empty list, never a silent failure.</summary>
    Task<SkillPushToNotebooksResultDto> PushSkillToNotebooksForGuideAsync(
        Guid guideId,
        string skillName,
        CancellationToken cancellationToken = default);
}
