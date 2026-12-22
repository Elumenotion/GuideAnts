using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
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
                type: "uniqueidentifier",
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
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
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
