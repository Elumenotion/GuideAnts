using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class DropAssistantIsGlobal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Assistants_IsGlobal_Kind_Name",
                table: "Assistants");

            migrationBuilder.DropColumn(
                name: "IsGlobal",
                table: "Assistants");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsGlobal",
                table: "Assistants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Assistants_IsGlobal_Kind_Name",
                table: "Assistants",
                columns: new[] { "IsGlobal", "Kind", "Name" });
        }
    }
}
