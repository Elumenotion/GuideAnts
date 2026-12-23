using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
{
    /// <inheritdoc />
    public partial class EnforceProjectTeam : Migration
    {
        /// <inheritdoc />
        // Deterministic id of the built-in System team; mirrors
        // GuideAntsSystemSeeder.SystemTeamId and the backfill below.
        private static readonly Guid SystemTeamId = Guid.Parse("00000000-0000-0000-0000-000000005359");

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Teams.CreatedByUserId becomes optional so the System team can
            // exist before any user account does (bootstrap seeder).
            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            // Insert the System team (no creator, no memberships). Deterministic
            // id keeps the backfill and the seeder in agreement.
            migrationBuilder.Sql(
                $"""
                IF NOT EXISTS (SELECT 1 FROM dbo.Teams WHERE Id = '{SystemTeamId}')
                BEGIN
                    INSERT INTO dbo.Teams (Id, Name, CreatedByUserId, Created)
                    VALUES ('{SystemTeamId}', 'System', NULL, GETUTCDATE());
                END
                """);

            // Every existing teamless project (in practice the hidden system
            // project) moves into the System team before the column becomes
            // NOT NULL.
            migrationBuilder.Sql(
                $"""
                UPDATE dbo.Projects
                SET TeamId = '{SystemTeamId}'
                WHERE TeamId IS NULL;
                """);

            // The rule itself: a project must always have a team. NOT NULL plus
            // the existing FK_Projects_Teams_TeamId is the database constraint.
            migrationBuilder.AlterColumn<Guid>(
                name: "TeamId",
                table: "Projects",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Undo order: make Projects.TeamId nullable again, then drop the
            // System team (its projects keep the team id; the column is nullable
            // so nothing breaks, but the team row must go before CreatedByUserId
            // becomes required again only if it has no projects).
            migrationBuilder.AlterColumn<Guid>(
                name: "TeamId",
                table: "Projects",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            // Only safe to drop the System team when no project points at it;
            // otherwise leave the row (Down is a developer affordance, EF never
            // runs it automatically).
            migrationBuilder.Sql(
                $"""
                IF NOT EXISTS (SELECT 1 FROM dbo.Projects WHERE TeamId = '{SystemTeamId}')
                    AND NOT EXISTS (SELECT 1 FROM dbo.TeamMemberships WHERE TeamId = '{SystemTeamId}')
                    AND NOT EXISTS (SELECT 1 FROM dbo.TeamAssistantEnvironments WHERE TeamId = '{SystemTeamId}')
                BEGIN
                    DELETE FROM dbo.Teams WHERE Id = '{SystemTeamId}';
                END
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
