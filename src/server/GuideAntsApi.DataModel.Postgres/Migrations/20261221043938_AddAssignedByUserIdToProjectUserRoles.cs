using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddAssignedByUserIdToProjectUserRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssignedByUserId",
                table: "ProjectUserRoles",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectUserRoles_AssignedByUserId",
                table: "ProjectUserRoles",
                column: "AssignedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectUserRoles_Users_AssignedByUserId",
                table: "ProjectUserRoles",
                column: "AssignedByUserId",
                principalTable: "Users",
                principalColumn: "Id");

            // Hand-written: deleting a user cascades through ProjectUserRoles.UserId
            // while this attribution FK is NO ACTION; defer the check to commit so
            // the cascade wins. Same shape as UserRoles.FK_UserRoles_Users_AssignedByUserId.
            migrationBuilder.Sql(
                "ALTER TABLE \"ProjectUserRoles\" ALTER CONSTRAINT \"FK_ProjectUserRoles_Users_AssignedByUserId\" DEFERRABLE INITIALLY DEFERRED;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProjectUserRoles_Users_AssignedByUserId",
                table: "ProjectUserRoles");

            migrationBuilder.DropIndex(
                name: "IX_ProjectUserRoles_AssignedByUserId",
                table: "ProjectUserRoles");

            migrationBuilder.DropColumn(
                name: "AssignedByUserId",
                table: "ProjectUserRoles");
        }
    }
}
