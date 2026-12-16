using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace telemed.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DoctorsAndClinicAddress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Doctors_Crm_CrmState",
                table: "Doctors");

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "Clinics",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Doctors_ClinicId_Crm_CrmState",
                table: "Doctors",
                columns: new[] { "ClinicId", "Crm", "CrmState" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Doctors_UserId",
                table: "Doctors",
                column: "UserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Doctors_ClinicId_Crm_CrmState",
                table: "Doctors");

            migrationBuilder.DropIndex(
                name: "IX_Doctors_UserId",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "Clinics");

            migrationBuilder.CreateIndex(
                name: "IX_Doctors_Crm_CrmState",
                table: "Doctors",
                columns: new[] { "Crm", "CrmState" },
                unique: true);
        }
    }
}
