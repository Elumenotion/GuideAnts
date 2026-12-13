using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using EFIndexAttribute = Microsoft.EntityFrameworkCore.IndexAttribute;

namespace GuideAntsApi.DataModel.Models;

/// <summary>
/// A project-level shared working folder (plan: shared-working-folders).
/// Metadata only — the bytes live under {FileStorage:Path}/projects/shared/{projectId}/{folderKey}
/// and are never stored in the database while they sit inside the share.
/// </summary>
[EFIndex(nameof(ProjectId), nameof(Status))]
[EFIndex(nameof(FolderKey), IsUnique = true)]
public class SharedWorkingFolder
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public Guid ProjectId { get; set; }

    public Project Project { get; set; } = null!;

    /// <summary>Display name and symlink leaf name (validated by HostFolderMountLeafValidator).</summary>
    [Required]
    [StringLength(255)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Server-internal storage key (slug + id suffix). Never projected in DTOs.</summary>
    [Required]
    [StringLength(128)]
    public string FolderKey { get; set; } = string.Empty;

    [Required]
    public SharedWorkingFolderStatus Status { get; set; } = SharedWorkingFolderStatus.Active;

    [Required]
    public Guid CreatedByUserId { get; set; }

    public User CreatedByUser { get; set; } = null!;

    [Required]
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [Required]
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    [StringLength(4000)]
    public string? ErrorMessage { get; set; }

    public ICollection<SharedWorkingFolderLink> Links { get; set; } = [];
}
