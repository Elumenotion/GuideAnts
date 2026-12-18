using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models;

public class NotificationUserState
{
    [Key] public Guid UserId { get; set; }
    public DateTime? LastOpenedUtc { get; set; }
    public DateTime? ClearedBeforeUtc { get; set; }
}
