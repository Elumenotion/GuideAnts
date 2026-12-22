using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models
{
    public class TeamMembership
    {
        [Required]
        public Guid TeamId { get; set; }

        public Team Team { get; set; } = null!;

        [Required]
        public Guid UserId { get; set; }

        public User User { get; set; } = null!;

        [Required]
        public TeamRole Role { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;
    }
}
