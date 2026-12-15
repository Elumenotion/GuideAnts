using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProjectPublishedApiModelNameIndexFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_ModelName",
                table: "ProjectPublishedApiModels");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_ModelName",
                table: "ProjectPublishedApiModels",
                columns: new[] { "ProjectPublishedApiId", "ModelName" },
                unique: true,
                filter: "\"ModelName\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_ModelName",
                table: "ProjectPublishedApiModels");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPublishedApiModels_ProjectPublishedApiId_ModelName",
                table: "ProjectPublishedApiModels",
                columns: new[] { "ProjectPublishedApiId", "ModelName" },
                unique: true);
        }
    }
}
