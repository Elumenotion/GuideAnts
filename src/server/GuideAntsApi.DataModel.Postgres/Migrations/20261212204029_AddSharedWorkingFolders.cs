using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddSharedWorkingFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SharedWorkingFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "guideants_ci"),
                    FolderKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "guideants_ci"),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    ErrorMessage = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "guideants_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedWorkingFolders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedWorkingFolders_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SharedWorkingFolders_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SharedWorkingFolderLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SharedWorkingFolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    NotebookId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkRelativePath = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "guideants_ci"),
                    LinkPhysicalPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false, collation: "guideants_ci"),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LastLinkedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ErrorMessage = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true, collation: "guideants_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedWorkingFolderLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedWorkingFolderLinks_Notebooks_NotebookId",
                        column: x => x.NotebookId,
                        principalTable: "Notebooks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SharedWorkingFolderLinks_SharedWorkingFolders_Share_3506e52d",
                        column: x => x.SharedWorkingFolderId,
                        principalTable: "SharedWorkingFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedWorkingFolderLinks_NotebookId_LinkRelativePat_49e7b57b",
                table: "SharedWorkingFolderLinks",
                columns: new[] { "NotebookId", "LinkRelativePath" },
                unique: true,
                filter: "\"Status\" IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_SharedWorkingFolderLinks_SharedWorkingFolderId_NotebookId",
                table: "SharedWorkingFolderLinks",
                columns: new[] { "SharedWorkingFolderId", "NotebookId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedWorkingFolders_CreatedByUserId",
                table: "SharedWorkingFolders",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedWorkingFolders_FolderKey",
                table: "SharedWorkingFolders",
                column: "FolderKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedWorkingFolders_ProjectId_Status",
                table: "SharedWorkingFolders",
                columns: new[] { "ProjectId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SharedWorkingFolderLinks");

            migrationBuilder.DropTable(
                name: "SharedWorkingFolders");
        }
    }
}
