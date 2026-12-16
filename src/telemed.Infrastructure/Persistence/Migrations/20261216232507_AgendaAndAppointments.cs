using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace telemed.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgendaAndAppointments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Médicos já cadastrados: consultas de 30 min, teleconsulta e presencial (os padrões da entidade).
            migrationBuilder.AddColumn<bool>(
                name: "OffersInPerson",
                table: "Doctors",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "OffersTelehealth",
                table: "Doctors",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "SlotMinutes",
                table: "Doctors",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.CreateTable(
                name: "Appointments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    DoctorId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelReason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReminderSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Appointments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DoctorBlocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    DoctorId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DoctorBlocks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DoctorScheduleRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    DoctorId = table.Column<Guid>(type: "uuid", nullable: false),
                    DayOfWeek = table.Column<int>(type: "integer", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DoctorScheduleRules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicId_DoctorId_StartsAt",
                table: "Appointments",
                columns: new[] { "ClinicId", "DoctorId", "StartsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicId_PatientId_StartsAt",
                table: "Appointments",
                columns: new[] { "ClinicId", "PatientId", "StartsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicId_StartsAt",
                table: "Appointments",
                columns: new[] { "ClinicId", "StartsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_MedicoHorarioAtivo",
                table: "Appointments",
                columns: new[] { "DoctorId", "StartsAt" },
                unique: true,
                filter: "\"Status\" IN ('awaiting_confirmation', 'confirmed')");

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_PacienteHorarioAtivo",
                table: "Appointments",
                columns: new[] { "PatientId", "StartsAt" },
                unique: true,
                filter: "\"Status\" IN ('awaiting_confirmation', 'confirmed')");

            migrationBuilder.CreateIndex(
                name: "IX_DoctorBlocks_ClinicId_DoctorId_StartDate",
                table: "DoctorBlocks",
                columns: new[] { "ClinicId", "DoctorId", "StartDate" });

            migrationBuilder.CreateIndex(
                name: "IX_DoctorScheduleRules_ClinicId_DoctorId_DayOfWeek",
                table: "DoctorScheduleRules",
                columns: new[] { "ClinicId", "DoctorId", "DayOfWeek" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Appointments");

            migrationBuilder.DropTable(
                name: "DoctorBlocks");

            migrationBuilder.DropTable(
                name: "DoctorScheduleRules");

            migrationBuilder.DropColumn(
                name: "OffersInPerson",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "OffersTelehealth",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "SlotMinutes",
                table: "Doctors");
        }
    }
}
