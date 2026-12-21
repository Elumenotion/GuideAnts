using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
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
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerTeamId",
                table: "Assistants",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProjectUserRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "GETUTCDATE()")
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
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "GETUTCDATE()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Teams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Teams_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TeamMemberships",
                columns: table => new
                {
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "GETUTCDATE()")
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
                filter: "[OwnerTeamId] IS NOT NULL");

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
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Teams_TeamId",
                table: "Projects",
                column: "TeamId",
                principalTable: "Teams",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // P1 backfill. Guard: users exist but none is an active global admin
            // (Role.Admin AND ApprovedAt IS NOT NULL) -> fail loudly rather than
            // create an ownerless team. Empty Users (fresh database) is a no-op.
            migrationBuilder.Sql(
                """
                IF EXISTS (SELECT 1 FROM dbo.Users)
                   AND NOT EXISTS (
                       SELECT 1 FROM dbo.UserRoles ur
                       JOIN dbo.Users u ON u.Id = ur.UserId
                       WHERE ur.Role = 3 AND u.ApprovedAt IS NOT NULL)
                BEGIN
                    THROW 51022, 'AddTeamsAndProjectRoles backfill failed: no active global admin (Role.Admin with ApprovedAt set). Refusing to create an ownerless default team.', 1;
                END;
                """);

            migrationBuilder.Sql(
                """
                DECLARE @FirstAdminId uniqueidentifier =
                    (SELECT TOP (1) ur.UserId
                     FROM dbo.UserRoles ur
                     JOIN dbo.Users u ON u.Id = ur.UserId
                     WHERE ur.Role = 3 AND u.ApprovedAt IS NOT NULL
                     ORDER BY u.Created ASC, u.Id ASC);
                DECLARE @TeamId uniqueidentifier = NEWID();

                IF @FirstAdminId IS NOT NULL
                BEGIN
                    INSERT INTO dbo.Teams (Id, Name, CreatedByUserId, Created)
                    VALUES (@TeamId, 'Default Team', @FirstAdminId, GETUTCDATE());

                    INSERT INTO dbo.TeamMemberships (TeamId, UserId, Role, Created)
                    SELECT @TeamId, u.Id, 1, GETUTCDATE()
                    FROM dbo.UserRoles ur
                    JOIN dbo.Users u ON u.Id = ur.UserId
                    WHERE ur.Role = 3 AND u.ApprovedAt IS NOT NULL;

                    INSERT INTO dbo.TeamMemberships (TeamId, UserId, Role, Created)
                    SELECT @TeamId, u.Id, 2, GETUTCDATE()
                    FROM dbo.Users u
                    WHERE u.ApprovedAt IS NOT NULL
                      AND NOT EXISTS (
                          SELECT 1 FROM dbo.UserRoles ur
                          WHERE ur.UserId = u.Id AND ur.Role = 3);

                    UPDATE dbo.Projects
                    SET TeamId = @TeamId
                    WHERE TeamId IS NULL AND Deleted = 0 AND IsSystemProject = 0;

                    INSERT INTO dbo.ProjectUserRoles (Id, ProjectId, UserId, Role, Created)
                    SELECT NEWID(), p.Id, ur.UserId, 1, GETUTCDATE()
                    FROM dbo.Projects p
                    JOIN dbo.UserRoles ur ON ur.Role = 3
                    JOIN dbo.Users u ON u.Id = ur.UserId AND u.ApprovedAt IS NOT NULL
                    WHERE p.TeamId = @TeamId;

                    INSERT INTO dbo.ProjectUserRoles (Id, ProjectId, UserId, Role, Created)
                    SELECT NEWID(), p.Id, ur.UserId, 2, GETUTCDATE()
                    FROM dbo.Projects p
                    JOIN dbo.UserRoles ur ON ur.Role = 2
                    JOIN dbo.Users u ON u.Id = ur.UserId AND u.ApprovedAt IS NOT NULL
                    WHERE p.TeamId = @TeamId;

                    INSERT INTO dbo.ProjectUserRoles (Id, ProjectId, UserId, Role, Created)
                    SELECT NEWID(), p.Id, ur.UserId, 3, GETUTCDATE()
                    FROM dbo.Projects p
                    JOIN dbo.UserRoles ur ON ur.Role = 1
                    JOIN dbo.Users u ON u.Id = ur.UserId AND u.ApprovedAt IS NOT NULL
                    WHERE p.TeamId = @TeamId;
                END;

                UPDATE dbo.Assistants
                SET IsGlobal = 1
                WHERE OwnerTeamId IS NULL;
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
