using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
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
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            // Insert the System team (no creator, no memberships). Deterministic
            // id keeps the backfill and the seeder in agreement.
            migrationBuilder.Sql(
                $"""
                INSERT INTO "Teams" ("Id", "Name", "CreatedByUserId", "Created")
                VALUES ('{SystemTeamId}', 'System', NULL, statement_timestamp())
                ON CONFLICT ("Id") DO NOTHING;
                """);

            // Every existing teamless project (in practice the hidden system
            // project) moves into the System team before the column becomes
            // NOT NULL.
            migrationBuilder.Sql(
                $"""
                UPDATE "Projects"
                SET "TeamId" = '{SystemTeamId}'
                WHERE "TeamId" IS NULL;
                """);

            // The rule itself: a project must always have a team. NOT NULL plus
            // the existing FK_Projects_Teams_TeamId is the database constraint.
            migrationBuilder.AlterColumn<Guid>(
                name: "TeamId",
                table: "Projects",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Undo order: make Projects.TeamId nullable again, then drop the
            // System team (only when nothing points at it; Down is a developer
            // affordance, EF never runs it automatically).
            migrationBuilder.AlterColumn<Guid>(
                name: "TeamId",
                table: "Projects",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.Sql(
                $"""
                DELETE FROM "Teams"
                WHERE "Id" = '{SystemTeamId}'
                  AND NOT EXISTS (SELECT 1 FROM "Projects" WHERE "TeamId" = '{SystemTeamId}')
                  AND NOT EXISTS (SELECT 1 FROM "TeamMemberships" WHERE "TeamId" = '{SystemTeamId}')
                  AND NOT EXISTS (SELECT 1 FROM "TeamAssistantEnvironments" WHERE "TeamId" = '{SystemTeamId}');
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "Teams",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
