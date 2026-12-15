using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectPublishedApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectPublishedApis",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    WireApiConfigJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ApiKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "GETUTCDATE()"),
                    Updated = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectPublishedApis", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectPublishedApis_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectPublishedApiModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectPublishedApiId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GuideId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    NotebookId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "GETUTCDATE()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectPublishedApiModels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectPublishedApiModels_Assistants_GuideId",
                        column: x => x.GuideId,
                        principalTable: "Assistants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProjectPublishedApiModels_ProjectPublishedApis_ProjectPublishedApiId",
                        column: x => x.ProjectPublishedApiId,
                        principalTable: "ProjectPublishedApis",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApiModels_GuideId",
                table: "ProjectPublishedApiModels",
                column: "GuideId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_GuideId",
                table: "ProjectPublishedApiModels",
                columns: new[] { "ProjectPublishedApiId", "GuideId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_ModelName",
                table: "ProjectPublishedApiModels",
                columns: new[] { "ProjectPublishedApiId", "ModelName" },
                unique: true,
                filter: "[ModelName] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApis_ProjectId",
                table: "ProjectPublishedApis",
                column: "ProjectId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectPublishedApiModels");

            migrationBuilder.DropTable(
                name: "ProjectPublishedApis");
        }
    }
}
