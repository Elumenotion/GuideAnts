using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models
{
    /// <summary>
    /// Join table for a guide's crew of assistants.
    /// Links a Guide (Assistant with Kind=Guide) to the Assistants in its crew.
    /// </summary>
    public class GuideMember
    {
        [Required]
        public Guid GuideId { get; set; }
        public Assistant Guide { get; set; } = null!;

        [Required]
        public Guid AssistantId { get; set; }
        public Assistant Assistant { get; set; } = null!;

        /// <summary>
        /// Optional display order within the crew.
        /// </summary>
        public int? DisplayOrder { get; set; }

        /// <summary>
        /// Optional override for max tool calls when this member is invoked via Agent.Invoke.
        /// Null = use the child assistant's MaxToolCallsPerTurn.
        /// </summary>
        public int? MaxToolCallsPerInvocation { get; set; }

        /// <summary>
        /// When true, Agent.Invoke does not prepend the parent turn's tool calls and results
        /// to this member's instructions. Default false = include them (existing behavior).
        /// </summary>
        public bool ExcludeCurrentTurnToolContext { get; set; }

        [Required]
        public DateTime Created { get; set; } = DateTime.UtcNow;
    }
}

