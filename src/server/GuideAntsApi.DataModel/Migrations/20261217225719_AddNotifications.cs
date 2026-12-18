using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
{
    /// <inheritdoc />
    public partial class AddNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "StartedByUserId",
                table: "LocalModelOperations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Category = table.Column<byte>(type: "tinyint", nullable: false),
                    Audience = table.Column<byte>(type: "tinyint", nullable: false),
                    RecipientUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StartedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WorkKind = table.Column<byte>(type: "tinyint", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ErrorText = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    GroupKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastActivityUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ItemCount = table.Column<int>(type: "int", nullable: false),
                    FixedCount = table.Column<int>(type: "int", nullable: false),
                    FixedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FoundAtUpgrade = table.Column<bool>(type: "bit", nullable: false),
                    LinkKind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NotebookId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssistantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ScheduledJobId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SettingsTab = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationSystemStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    BackfillCompletedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationSystemStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationUserStates",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastOpenedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClearedBeforeUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationUserStates", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "NotificationItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NotificationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubjectKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    JobType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    LinkKind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NotebookId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssistantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RelativePath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    FailedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    FixedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationItems_Notifications_NotificationId",
                        column: x => x.NotificationId,
                        principalTable: "Notifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationItems_NotificationId_SubjectKey",
                table: "NotificationItems",
                columns: new[] { "NotificationId", "SubjectKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationItems_SubjectKey_FixedUtc",
                table: "NotificationItems",
                columns: new[] { "SubjectKey", "FixedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_Audience_LastActivityUtc",
                table: "Notifications",
                columns: new[] { "Audience", "LastActivityUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_GroupKey_LastActivityUtc",
                table: "Notifications",
                columns: new[] { "GroupKey", "LastActivityUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientUserId_LastActivityUtc",
                table: "Notifications",
                columns: new[] { "RecipientUserId", "LastActivityUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NotificationItems");

            migrationBuilder.DropTable(
                name: "NotificationSystemStates");

            migrationBuilder.DropTable(
                name: "NotificationUserStates");

            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropColumn(
                name: "StartedByUserId",
                table: "LocalModelOperations");
        }
    }
}
