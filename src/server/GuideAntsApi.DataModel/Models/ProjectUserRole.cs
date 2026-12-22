using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GuideAntsApi.DataModel.Models
{
    public class ProjectUserRole
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        public Guid ProjectId { get; set; }

        public Project Project { get; set; } = null!;

        [Required]
        public Guid UserId { get; set; }

        public User User { get; set; } = null!;

        [Required]
        public ProjectRole Role { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The user who assigned this project role (the acting admin for D1
        /// self-serve rows, the staffing project/team Owner otherwise).
        /// Null for rows created before this column existed.
        /// </summary>
        public Guid? AssignedByUserId { get; set; }

        public User? AssignedByUser { get; set; }
    }
}
