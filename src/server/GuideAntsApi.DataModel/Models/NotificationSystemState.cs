using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models;

public class NotificationSystemState
{
    [Key] public int Id { get; set; }
    public DateTime? BackfillCompletedUtc { get; set; }
}
