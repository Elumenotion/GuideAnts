using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class SyncWithUpstreamModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSynthetic",
                table: "NotebookConversationMessages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ServiceLocalModelInstallations",
                columns: table => new
                {
                    ServiceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "guideants_ci"),
                    ModelRef = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "guideants_ci"),
                    ContentKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "guideants_ci"),
                    CatalogId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true, collation: "guideants_ci"),
                    CatalogVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "guideants_ci"),
                    RequestedRevision = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "guideants_ci"),
                    TargetDirectory = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true, collation: "guideants_ci"),
                    LastOperationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "guideants_ci"),
                    ArtifactsJson = table.Column<string>(type: "text", nullable: false, collation: "guideants_ci"),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "guideants_ci"),
                    ObservedState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true, collation: "guideants_ci"),
                    ObservedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ObservedError = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true, collation: "guideants_ci"),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceLocalModelInstallations", x => new { x.ServiceId, x.ModelRef });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceLocalModelInstallations_ServiceId",
                table: "ServiceLocalModelInstallations",
                column: "ServiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServiceLocalModelInstallations");

            migrationBuilder.DropColumn(
                name: "IsSynthetic",
                table: "NotebookConversationMessages");
        }
    }
}
