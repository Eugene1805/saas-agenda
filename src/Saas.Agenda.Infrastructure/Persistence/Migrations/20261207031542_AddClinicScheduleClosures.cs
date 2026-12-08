using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Agenda.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicScheduleClosures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clinic_schedule_closures",
                schema: "agenda",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date_gmt6 = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    updated_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinic_schedule_closures", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_clinic_schedule_closures_tenant_date",
                schema: "agenda",
                table: "clinic_schedule_closures",
                columns: new[] { "tenant_id", "date_gmt6" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "clinic_schedule_closures",
                schema: "agenda");
        }
    }
}
