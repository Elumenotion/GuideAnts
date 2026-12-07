using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <summary>
    /// The Postgres counterpart of the SQL Server migrations merged from upstream on 2026-12-07:
    /// <c>AddSkillCatalog</c> and <c>AddCrewMemberExcludeCurrentTurnToolContext</c> (generated from the model), plus
    /// the <c>GetImageForInspection</c> tool row that <c>AddVisionRetrievalTool</c> inserts and
    /// <c>UpdateVisionRetrievalToolToFourImages</c> updates. Those two write the row with hand-written data operations,
    /// not <c>HasData</c>, so EF doesn't generate it for Postgres; it is inserted here with its final values.
    /// </summary>
    public partial class SyncWithUpstream20261207 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ExcludeCurrentTurnToolContext",
                table: "GuideMembers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "CatalogVersion",
                table: "AssistantSkillMetas",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SkillId",
                table: "AssistantSkillMetas",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Skills",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "guideants_ci"),
                    Description = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false, collation: "guideants_ci"),
                    CurrentVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedFromAssistantId = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedFromSkillName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "guideants_ci"),
                    IsGlobal = table.Column<bool>(type: "boolean", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    Updated = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Skills", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SkillVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SkillId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "guideants_ci"),
                    Description = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false, collation: "guideants_ci"),
                    RequiresToolsetsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    RequiresToolsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    FallbackForToolsetsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    FallbackForToolsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    PlatformsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SkillVersions_Skills_SkillId",
                        column: x => x.SkillId,
                        principalTable: "Skills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SkillFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SkillVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RelativePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false, collation: "guideants_ci"),
                    ContentBytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "guideants_ci"),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SkillFiles_SkillVersions_SkillVersionId",
                        column: x => x.SkillVersionId,
                        principalTable: "SkillVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssistantSkillMetas_SkillId",
                table: "AssistantSkillMetas",
                column: "SkillId");

            migrationBuilder.CreateIndex(
                name: "IX_SkillFiles_SkillVersionId_RelativePath_Unique",
                table: "SkillFiles",
                columns: new[] { "SkillVersionId", "RelativePath" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Skills_Name_Unique",
                table: "Skills",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SkillVersions_SkillId_Version_Unique",
                table: "SkillVersions",
                columns: new[] { "SkillId", "Version" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AssistantSkillMetas_Skills_SkillId",
                table: "AssistantSkillMetas",
                column: "SkillId",
                principalTable: "Skills",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Hand-written: the SQL Server row of AddVisionRetrievalTool, as UpdateVisionRetrievalToolToFourImages leaves it.
            migrationBuilder.InsertData(
                table: "Tools",
                columns: new[] { "Id", "Category", "Created", "Description", "DisplayName", "DisplayOrder", "IsActive", "ToolType", "Updated" },
                values: new object[] { new Guid("b0000000-0000-0000-0000-00000000000f"), "Media", new DateTime(2025, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "Retrieve up to four images from the notebook and present them to the model for visual inspection.", "Inspect Image", 6, true, "GetImageForInspection", new DateTime(2025, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc) });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Tools",
                keyColumn: "Id",
                keyValue: new Guid("b0000000-0000-0000-0000-00000000000f"));

            migrationBuilder.DropForeignKey(
                name: "FK_AssistantSkillMetas_Skills_SkillId",
                table: "AssistantSkillMetas");

            migrationBuilder.DropTable(
                name: "SkillFiles");

            migrationBuilder.DropTable(
                name: "SkillVersions");

            migrationBuilder.DropTable(
                name: "Skills");

            migrationBuilder.DropIndex(
                name: "IX_AssistantSkillMetas_SkillId",
                table: "AssistantSkillMetas");

            migrationBuilder.DropColumn(
                name: "ExcludeCurrentTurnToolContext",
                table: "GuideMembers");

            migrationBuilder.DropColumn(
                name: "CatalogVersion",
                table: "AssistantSkillMetas");

            migrationBuilder.DropColumn(
                name: "SkillId",
                table: "AssistantSkillMetas");
        }
    }
}
