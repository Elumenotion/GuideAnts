using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddSubAgentTool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Tools",
                columns: new[] { "Id", "Category", "Created", "Description", "DisplayName", "DisplayOrder", "IsActive", "ToolType", "Updated" },
                values: new object[] { new Guid("b0000000-0000-0000-0000-000000000010"), "Agents", new DateTime(2025, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "Spawns a one-level subagent of this guide. The subagent runs with this guide's definition and tools (except the subagent tool itself) and returns its last message.", "Invoke Subagent", 0, true, "InvokeSubAgent", null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Tools",
                keyColumn: "Id",
                keyValue: new Guid("b0000000-0000-0000-0000-000000000010"));
        }
    }
}
