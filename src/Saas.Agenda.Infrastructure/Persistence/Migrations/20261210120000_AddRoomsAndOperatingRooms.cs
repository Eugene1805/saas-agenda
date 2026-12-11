using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Agenda.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddRoomsAndOperatingRooms : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "consultation_rooms",
            schema: "agenda",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                location = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_consultation_rooms", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "operating_rooms",
            schema: "agenda",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                location = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                equipment_notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_operating_rooms", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "consultation_room_assignments",
            schema: "agenda",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                consultation_room_id = table.Column<Guid>(type: "uuid", nullable: false),
                specialist_id = table.Column<Guid>(type: "uuid", nullable: false),
                specialist_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                end_date = table.Column<DateOnly>(type: "date", nullable: false),
                daily_start_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                daily_end_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                days_of_week_csv = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_consultation_room_assignments", x => x.id);
                table.CheckConstraint("ck_room_assign_valid_dates", "end_date >= start_date");
                table.CheckConstraint("ck_room_assign_valid_times", "daily_end_time > daily_start_time");
                table.ForeignKey(
                    name: "FK_consultation_room_assignments_consultation_rooms_consultati~",
                    column: x => x.consultation_room_id,
                    principalSchema: "agenda",
                    principalTable: "consultation_rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "operating_room_reservations",
            schema: "agenda",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                operating_room_id = table.Column<Guid>(type: "uuid", nullable: false),
                specialist_id = table.Column<Guid>(type: "uuid", nullable: false),
                specialist_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                requested_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                requested_by_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                reserved_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reserved_end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                duration_minutes = table.Column<int>(type: "integer", nullable: false),
                purpose = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                decided_by_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                decided_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                decision_note = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_operating_room_reservations", x => x.id);
                table.CheckConstraint("ck_or_res_valid_duration", "duration_minutes >= 15 AND duration_minutes <= 720 AND reserved_end_utc > reserved_start_utc");
                table.ForeignKey(
                    name: "FK_operating_room_reservations_operating_rooms_operating_room_~",
                    column: x => x.operating_room_id,
                    principalSchema: "agenda",
                    principalTable: "operating_rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_room_assign_tenant_room_dates",
            schema: "agenda",
            table: "consultation_room_assignments",
            columns: new[] { "tenant_id", "consultation_room_id", "start_date" });

        migrationBuilder.CreateIndex(
            name: "ix_room_assign_tenant_spec_dates",
            schema: "agenda",
            table: "consultation_room_assignments",
            columns: new[] { "tenant_id", "specialist_id", "start_date" });

        migrationBuilder.CreateIndex(
            name: "IX_consultation_room_assignments_consultation_room_id",
            schema: "agenda",
            table: "consultation_room_assignments",
            column: "consultation_room_id");

        migrationBuilder.CreateIndex(
            name: "uq_consultation_rooms_tenant_code",
            schema: "agenda",
            table: "consultation_rooms",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_or_reservations_tenant_room_start",
            schema: "agenda",
            table: "operating_room_reservations",
            columns: new[] { "tenant_id", "operating_room_id", "reserved_start_utc" });

        migrationBuilder.CreateIndex(
            name: "ix_or_reservations_tenant_spec_start",
            schema: "agenda",
            table: "operating_room_reservations",
            columns: new[] { "tenant_id", "specialist_id", "reserved_start_utc" });

        migrationBuilder.CreateIndex(
            name: "IX_operating_room_reservations_operating_room_id",
            schema: "agenda",
            table: "operating_room_reservations",
            column: "operating_room_id");

        migrationBuilder.CreateIndex(
            name: "uq_operating_rooms_tenant_code",
            schema: "agenda",
            table: "operating_rooms",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.Sql(
            """
            ALTER TABLE agenda.operating_room_reservations
            ADD CONSTRAINT ex_operating_room_reservations_confirmed_no_overlap
            EXCLUDE USING gist (
                tenant_id WITH =,
                operating_room_id WITH =,
                tstzrange(reserved_start_utc, reserved_end_utc, '[)') WITH &&
            )
            WHERE (status IN ('CONFIRMADA', 'COMPLETADA'));
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE agenda.operating_room_reservations
            DROP CONSTRAINT IF EXISTS ex_operating_room_reservations_confirmed_no_overlap;
            """);

        migrationBuilder.DropTable(
            name: "consultation_room_assignments",
            schema: "agenda");

        migrationBuilder.DropTable(
            name: "operating_room_reservations",
            schema: "agenda");

        migrationBuilder.DropTable(
            name: "consultation_rooms",
            schema: "agenda");

        migrationBuilder.DropTable(
            name: "operating_rooms",
            schema: "agenda");
    }
}
