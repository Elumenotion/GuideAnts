using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.IntegrationTests.Infrastructure;

/// <summary>
/// P2 test fixture: seeds a DB-backed identity for the synthetic integration
/// token (DefaultAuthenticatedUserId, no security stamp) plus a team and an
/// Owner membership, so POST /api/projects succeeds under D4 enforcement.
/// Call from a test class's [TestInitialize] before any API call. Idempotent
/// per user id: re-seeding is a no-op when the user already exists.
/// </summary>
internal static class ProjectAccessTestSeeding
{
    public static readonly Guid DefaultUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static Task EnsureDefaultUserTeamAsync(IServiceProvider services, Role role = Role.Admin)
        => EnsureUserTeamAsync(services, DefaultUserId, "Integration Test User", "integration.user@guideants.local", role);

    public static async Task EnsureUserTeamAsync(IServiceProvider services, Guid userId, string name, string email, Role role = Role.Admin)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await db.Users.FindAsync(userId);
        if (user is null)
        {
            user = new User
            {
                Id = userId,
                Name = name,
                Email = email,
                ApprovedAt = DateTime.UtcNow
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        if (!await db.UserRoles.AnyAsync(r => r.UserId == userId))
        {
            db.UserRoles.Add(new UserRole { UserId = userId, Role = role });
            await db.SaveChangesAsync();
        }

        if (!await db.TeamMemberships.AnyAsync(m => m.UserId == userId))
        {
            var team = new GuideAntsApi.DataModel.Models.Team
            {
                Name = "Integration Test Team",
                CreatedByUserId = userId
            };
            db.Teams.Add(team);
            await db.SaveChangesAsync();
            db.TeamMemberships.Add(new TeamMembership
            {
                TeamId = team.Id,
                UserId = userId,
                Role = TeamRole.Owner
            });
            await db.SaveChangesAsync();
        }
    }
}
