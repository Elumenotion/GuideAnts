using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamAssistantEnvironment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TeamAssistantEnvironments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TeamId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssistantId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnvironmentConfigJson = table.Column<string>(type: "text", nullable: true, collation: "guideants_ci"),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    Updated = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamAssistantEnvironments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TeamAssistantEnvironments_Assistants_AssistantId",
                        column: x => x.AssistantId,
                        principalTable: "Assistants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TeamAssistantEnvironments_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TeamAssistantEnvironments_AssistantId",
                table: "TeamAssistantEnvironments",
                column: "AssistantId");

            migrationBuilder.CreateIndex(
                name: "IX_TeamAssistantEnvironments_TeamId_AssistantId_Unique",
                table: "TeamAssistantEnvironments",
                columns: new[] { "TeamId", "AssistantId" },
                unique: true);

            // R9 backfill: first project-level environment row per (team, assistant) becomes the
            // team row - first by Created, then by ProjectId. Guarded with NOT EXISTS on the target
            // unique key and executed inside the migration transaction, so applying against a
            // database that already has team rows can never hit a duplicate-key crash.
            migrationBuilder.Sql("""
INSERT INTO "TeamAssistantEnvironments" ("Id", "TeamId", "AssistantId", "EnvironmentConfigJson", "Created")
SELECT gen_random_uuid(), p."TeamId", pae."AssistantId", pae."EnvironmentConfigJson", pae."Created"
FROM "ProjectAssistantEnvironments" pae
INNER JOIN "Projects" p ON p."Id" = pae."ProjectId"
WHERE p."TeamId" IS NOT NULL
  AND NOT EXISTS (
      SELECT 1 FROM "TeamAssistantEnvironments" tae
      WHERE tae."TeamId" = p."TeamId" AND tae."AssistantId" = pae."AssistantId")
  AND NOT EXISTS (
      SELECT 1
      FROM "ProjectAssistantEnvironments" earlier
      INNER JOIN "Projects" ep ON ep."Id" = earlier."ProjectId"
      WHERE ep."TeamId" = p."TeamId"
        AND earlier."AssistantId" = pae."AssistantId"
        AND (earlier."Created" < pae."Created"
             OR (earlier."Created" = pae."Created" AND earlier."ProjectId" < pae."ProjectId")));
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TeamAssistantEnvironments");
        }
    }
}
