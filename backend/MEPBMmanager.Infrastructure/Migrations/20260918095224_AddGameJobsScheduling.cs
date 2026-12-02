using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MEPBMmanager.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGameJobsScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Reminder40Sent",
                table: "Turns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Reminder80Sent",
                table: "Turns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSetupAdminReportUtc",
                table: "Games",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SetupDeadlineUtc",
                table: "Games",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SetupReminderDay3Sent",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SetupReminderDay5Sent",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Reminder40Sent",
                table: "Turns");

            migrationBuilder.DropColumn(
                name: "Reminder80Sent",
                table: "Turns");

            migrationBuilder.DropColumn(
                name: "LastSetupAdminReportUtc",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "SetupDeadlineUtc",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "SetupReminderDay3Sent",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "SetupReminderDay5Sent",
                table: "Games");
        }
    }
}
