using System.Security.Cryptography;
using System.Text;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.BackgroundJobs.Notifications;

public static class NotificationGroupKey
{
    /// <summary>Lowercase hex SHA-256 (64 chars) of "{category}|{audience}|{kind}|{systemSubjectKey}|{normalizedError}".</summary>
    public static string Compute(NotificationCategory category, NotificationAudience audience,
        NotificationWorkKind kind, string? systemSubjectKey, string normalizedError)
    {
        var raw = $"{category}|{audience}|{kind}|{systemSubjectKey}|{normalizedError}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }
}
