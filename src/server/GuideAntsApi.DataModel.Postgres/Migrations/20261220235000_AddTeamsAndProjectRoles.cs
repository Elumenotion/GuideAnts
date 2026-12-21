using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamsAndProjectRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TeamId",
                table: "Projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerTeamId",
                table: "Assistants",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProjectUserRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectUserRoles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectUserRoles_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectUserRoles_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Teams",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "guideants_ci"),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Teams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Teams_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TeamMemberships",
                columns: table => new
                {
                    TeamId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamMemberships", x => new { x.TeamId, x.UserId });
                    table.ForeignKey(
                        name: "FK_TeamMemberships_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TeamMemberships_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TeamId",
                table: "Projects",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_Assistants_OwnerTeamId_Kind",
                table: "Assistants",
                columns: new[] { "OwnerTeamId", "Kind" });


            migrationBuilder.CreateIndex(
                name: "IX_Assistants_OwnerTeamId_Name_Unique",
                table: "Assistants",
                columns: new[] { "OwnerTeamId", "Name" },
                unique: true,
                filter: "\"OwnerTeamId\" IS NOT NULL");

            migrationBuilder.DropIndex(
                name: "IX_Assistants_Name",
                table: "Assistants");


            migrationBuilder.CreateIndex(
                name: "IX_ProjectUserRoles_ProjectId_UserId_Unique",
                table: "ProjectUserRoles",
                columns: new[] { "ProjectId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectUserRoles_UserId",
                table: "ProjectUserRoles",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TeamMemberships_UserId",
                table: "TeamMemberships",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Teams_CreatedByUserId",
                table: "Teams",
                column: "CreatedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Assistants_Teams_OwnerTeamId",
                table: "Assistants",
                column: "OwnerTeamId",
                principalTable: "Teams",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Teams_TeamId",
                table: "Projects",
                column: "TeamId",
                principalTable: "Teams",
                principalColumn: "Id");

            // P1 backfill. Guard: users exist but none is an active global admin
            // (Role.Admin AND ApprovedAt IS NOT NULL) -> fail loudly rather than
            // create an ownerless team. Empty Users (fresh database) is a no-op.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Users")
                       AND NOT EXISTS (
                           SELECT 1 FROM "UserRoles" ur
                           JOIN "Users" u ON u."Id" = ur."UserId"
                           WHERE ur."Role" = 3 AND u."ApprovedAt" IS NOT NULL)
                    THEN
                        RAISE EXCEPTION 'AddTeamsAndProjectRoles backfill failed: no active global admin (Role.Admin with ApprovedAt set). Refusing to create an ownerless default team.';
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                    first_admin_id uuid;
                    team_id uuid := gen_random_uuid();
                BEGIN
                    SELECT ur."UserId" INTO first_admin_id
                    FROM "UserRoles" ur
                    JOIN "Users" u ON u."Id" = ur."UserId"
                    WHERE ur."Role" = 3 AND u."ApprovedAt" IS NOT NULL
                    ORDER BY u."Created" ASC, u."Id" ASC
                    LIMIT 1;

                    IF first_admin_id IS NOT NULL THEN
                        INSERT INTO "Teams" ("Id", "Name", "CreatedByUserId", "Created")
                        VALUES (team_id, 'Default Team', first_admin_id, statement_timestamp());

                        INSERT INTO "TeamMemberships" ("TeamId", "UserId", "Role", "Created")
                        SELECT team_id, u."Id", 1, statement_timestamp()
                        FROM "UserRoles" ur
                        JOIN "Users" u ON u."Id" = ur."UserId"
                        WHERE ur."Role" = 3 AND u."ApprovedAt" IS NOT NULL;

                        INSERT INTO "TeamMemberships" ("TeamId", "UserId", "Role", "Created")
                        SELECT team_id, u."Id", 2, statement_timestamp()
                        FROM "Users" u
                        WHERE u."ApprovedAt" IS NOT NULL
                          AND NOT EXISTS (
                              SELECT 1 FROM "UserRoles" ur
                              WHERE ur."UserId" = u."Id" AND ur."Role" = 3);

                        UPDATE "Projects"
                        SET "TeamId" = team_id
                        WHERE "TeamId" IS NULL AND "Deleted" = false AND "IsSystemProject" = false;

                        INSERT INTO "ProjectUserRoles" ("Id", "ProjectId", "UserId", "Role", "Created")
                        SELECT gen_random_uuid(), p."Id", ur."UserId", 1, statement_timestamp()
                        FROM "Projects" p
                        JOIN "UserRoles" ur ON ur."Role" = 3
                        JOIN "Users" u ON u."Id" = ur."UserId" AND u."ApprovedAt" IS NOT NULL
                        WHERE p."TeamId" = team_id;

                        INSERT INTO "ProjectUserRoles" ("Id", "ProjectId", "UserId", "Role", "Created")
                        SELECT gen_random_uuid(), p."Id", ur."UserId", 2, statement_timestamp()
                        FROM "Projects" p
                        JOIN "UserRoles" ur ON ur."Role" = 2
                        JOIN "Users" u ON u."Id" = ur."UserId" AND u."ApprovedAt" IS NOT NULL
                        WHERE p."TeamId" = team_id;

                        INSERT INTO "ProjectUserRoles" ("Id", "ProjectId", "UserId", "Role", "Created")
                        SELECT gen_random_uuid(), p."Id", ur."UserId", 3, statement_timestamp()
                        FROM "Projects" p
                        JOIN "UserRoles" ur ON ur."Role" = 1
                        JOIN "Users" u ON u."Id" = ur."UserId" AND u."ApprovedAt" IS NOT NULL
                        WHERE p."TeamId" = team_id;
                    END IF;
                END $$;

                UPDATE "Assistants"
                SET "IsGlobal" = true
                WHERE "OwnerTeamId" IS NULL;
                """);


        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Assistants_Teams_OwnerTeamId",
                table: "Assistants");

            migrationBuilder.DropForeignKey(
                name: "FK_Projects_Teams_TeamId",
                table: "Projects");

            migrationBuilder.DropTable(
                name: "ProjectUserRoles");

            migrationBuilder.DropTable(
                name: "TeamMemberships");

            migrationBuilder.DropTable(
                name: "Teams");

            migrationBuilder.DropIndex(
                name: "IX_Projects_TeamId",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_Assistants_OwnerTeamId_Kind",
                table: "Assistants");

            migrationBuilder.DropIndex(
                name: "IX_Assistants_OwnerTeamId_Name_Unique",
                table: "Assistants");

            migrationBuilder.DropColumn(
                name: "TeamId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "OwnerTeamId",
                table: "Assistants");

            migrationBuilder.CreateIndex(
                name: "IX_Assistants_Name",
                table: "Assistants",
                column: "Name",
                unique: true);
        }
    }
}
