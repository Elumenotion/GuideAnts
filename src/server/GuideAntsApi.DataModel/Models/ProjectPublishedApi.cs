using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GuideAntsApi.DataModel.Models
{
    /// <summary>
    /// Project-level published wire API: exposes the project's configured guides
    /// (Assistant with Kind=Guide) as models through OpenAI/Anthropic-compatible
    /// endpoints. One row per project (unique ProjectId). The API key is required
    /// for service: a null <see cref="ApiKeyHash"/> means every request is rejected.
    /// </summary>
    public class ProjectPublishedApi
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The project this published API belongs to. Unique: exactly one
        /// published API configuration per project.
        /// </summary>
        [Required]
        public Guid ProjectId { get; set; }
        public Project Project { get; set; } = null!;

        /// <summary>
        /// Master enable. When false, all wire requests for this project are rejected.
        /// </summary>
        [Required]
        public bool Active { get; set; }

        /// <summary>
        /// Serialized configuration (alias map, max request sizes). Null by default:
        /// the facility has no configuration until the project opts in.
        /// </summary>
        public string? WireApiConfigJson { get; set; }

        /// <summary>
        /// SHA-256 hash of the project API key. Same convention as
        /// <see cref="PublishedGuide.ApiKeyHash"/>: the plain key is shown only once
        /// at creation/regeneration. When null, requests are rejected with 401.
        /// </summary>
        [StringLength(64)]
        public string? ApiKeyHash { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;

        public DateTime? Updated { get; set; }

        public ICollection<ProjectPublishedApiModel> Models { get; set; } = [];
    }
}
