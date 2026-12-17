using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace telemed.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeleconsultRoom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CallEndedAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CallStartedAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PatientWaitingAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CallEndedAt",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "CallStartedAt",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "PatientWaitingAt",
                table: "Appointments");
        }
    }
}
