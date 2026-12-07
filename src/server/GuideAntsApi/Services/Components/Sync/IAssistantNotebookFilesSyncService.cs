using GuideAntsApi.Models.Guides;

namespace GuideAntsApi.Services.Components.Sync;

/// <summary>
/// Re-materializes one guide's or one assistant's own Notebook Files (FolderKind "CodeInterpreter")
/// into the notebooks that use it, after the entity has been edited. The notebook-creation path
/// (<c>NotebookService.CopyGuideFilesToNotebookAsync</c>) is the initial writer; this service is the
/// post-save refresher and enforces exact match within the entity's own namespace:
/// a guide owns top-level <c>Resources/&lt;name&gt;</c>; a crew assistant owns
/// <c>Resources/crew-&lt;name&gt;/&lt;name&gt;</c>. Projections and <c>NotebookFile</c> rows follow the same
/// namespace. Anything the entity no longer holds is removed from that namespace only.
/// One sync never traverses to other assistants: a guide sync touches only the guide namespace
/// (crew folders untouched), and an assistant sync touches only its crew folders (in the notebooks
/// of the guides that have it in crew) - never the guides' own namespaces. Skill payloads under
/// <c>Resources/Skills/</c> are owned by the skill push surface.
/// </summary>
public interface IAssistantNotebookFilesSyncService
{
    /// <summary>Syncs this assistant's (guide or crew member's) Notebook Files to the notebooks
    /// that use it. Zero target notebooks is returned as an empty list, never a silent failure.</summary>
    Task<NotebookFilesSyncResultDto> SyncNotebookFilesAsync(
        Guid assistantId,
        CancellationToken cancellationToken = default);
}
