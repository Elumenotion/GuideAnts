using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GuideAntsApi.DataModel.Models
{
    public class Team
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        [StringLength(200)]
        public string Name { get; set; } = string.Empty;

        [Required]
        public Guid CreatedByUserId { get; set; }

        public User? CreatedByUser { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;

        public ICollection<TeamMembership> Memberships { get; set; } = [];
        public ICollection<Project> Projects { get; set; } = [];
        public ICollection<TeamAssistantEnvironment> AssistantEnvironments { get; set; } = [];
    }
}
