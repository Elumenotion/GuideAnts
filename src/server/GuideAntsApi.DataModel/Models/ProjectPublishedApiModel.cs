using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GuideAntsApi.DataModel.Models
{
    /// <summary>
    /// A guide (Assistant with Kind=Guide) exposed as a model by a
    /// <see cref="ProjectPublishedApi"/>. The model name clients see is
    /// <see cref="ModelName"/> when set, otherwise the guide's name.
    /// The backing notebook is created on first API invocation and remembered
    /// in <see cref="NotebookId"/>; it is never set by clients.
    /// </summary>
    public class ProjectPublishedApiModel
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        public Guid ProjectPublishedApiId { get; set; }
        public ProjectPublishedApi ProjectPublishedApi { get; set; } = null!;

        /// <summary>
        /// The guide (Assistant with Kind=Guide) this model resolves to.
        /// </summary>
        [Required]
        public Guid GuideId { get; set; }
        public Assistant Guide { get; set; } = null!;

        /// <summary>
        /// Model name clients use in requests. Null falls back to the guide's name.
        /// Unique per published API.
        /// </summary>
        [StringLength(100)]
        public string? ModelName { get; set; }

        /// <summary>
        /// Whether this model is offered by the published API. Disabled models are
        /// excluded from /models and rejected at request time.
        /// </summary>
        [Required]
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// The notebook serving this model, created on first API invocation
        /// ("{Guide.Name} for Project API"). Null until then. Server-managed.
        /// </summary>
        public Guid? NotebookId { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;
    }
}
