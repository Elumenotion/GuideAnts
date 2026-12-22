using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models;

/// <summary>
/// Team-bounded script execution environment configuration for a guide or assistant.
/// Sits between the guide's default environment and any project-level override:
/// runtime resolution is guide default &lt; team value &lt; project override, per variable.
/// Exactly one row per (TeamId, AssistantId).
/// </summary>
public class TeamAssistantEnvironment
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public Guid TeamId { get; set; }
    public Team Team { get; set; } = null!;

    [Required]
    public Guid AssistantId { get; set; }
    public Assistant Assistant { get; set; } = null!;

    public string? EnvironmentConfigJson { get; set; }

    [Required]
    public DateTime Created { get; set; } = DateTime.UtcNow;

    public DateTime? Updated { get; set; }
}
