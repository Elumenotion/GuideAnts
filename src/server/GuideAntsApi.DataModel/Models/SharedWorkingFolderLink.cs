using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using EFIndexAttribute = Microsoft.EntityFrameworkCore.IndexAttribute;

namespace GuideAntsApi.DataModel.Models;

/// <summary>
/// Per-notebook symlink link for a shared working folder (rows only — never bytes).
/// The filtered unique index on (NotebookId, LinkRelativePath) is configured in ApplicationDbContext.
/// </summary>
[EFIndex(nameof(SharedWorkingFolderId), nameof(NotebookId), IsUnique = true)]
public class SharedWorkingFolderLink
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public Guid SharedWorkingFolderId { get; set; }

    public SharedWorkingFolder SharedWorkingFolder { get; set; } = null!;

    [Required]
    public Guid NotebookId { get; set; }

    public Notebook Notebook { get; set; } = null!;

    /// <summary>Leaf folder name relative to the notebook root (collision key).</summary>
    [Required]
    [StringLength(255)]
    public string LinkRelativePath { get; set; } = string.Empty;

    [Required]
    [StringLength(1024)]
    public string LinkPhysicalPath { get; set; } = string.Empty;

    [Required]
    public SharedWorkingFolderLinkStatus Status { get; set; } = SharedWorkingFolderLinkStatus.PendingLink;

    public DateTime? LastLinkedUtc { get; set; }

    public DateTime? LastCheckedUtc { get; set; }

    [StringLength(4000)]
    public string? ErrorMessage { get; set; }
}
