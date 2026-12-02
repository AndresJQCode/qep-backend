using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorShifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operator_shifts",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    schedule_shift_id = table.Column<Guid>(type: "uuid", nullable: true),
                    shift_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    business_day = table.Column<DateOnly>(type: "date", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    scheduled_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    out_of_schedule = table.Column<bool>(type: "boolean", nullable: false),
                    extended_minutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operator_shifts", x => x.id);
                    table.CheckConstraint("CK_operator_shifts_end", "(ended_at IS NULL) = (end_reason IS NULL) AND (end_reason IS NULL OR end_reason IN ('Operator','ShiftEnd','MaxDuration'))");
                    table.CheckConstraint("CK_operator_shifts_end_kind", "end_kind IN ('Schedule','MaxDuration')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_operator_shifts_day",
                schema: "wms",
                table: "operator_shifts",
                columns: new[] { "tenant_id", "warehouse_id", "business_day" });

            migrationBuilder.CreateIndex(
                name: "IX_operator_shifts_due",
                schema: "wms",
                table: "operator_shifts",
                column: "ends_at",
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_operator_shifts_open",
                schema: "wms",
                table: "operator_shifts",
                columns: new[] { "tenant_id", "member_id" },
                unique: true,
                filter: "ended_at IS NULL");

            // Spec 2026-12-01 §4.8: quien está en turno al desplegar recibe su turno MaxDuration desde shift_started_at, para que el cierre
            // automático lo vea (un Available o Paused sin turno abierto no se cierra solo). El día al que pertenece sale de la zona del horario
            // de la bodega o, sin horario, de la del tenant (§4.5), leída de tenancy.tenants.time_zone por nombre. Mismo precedente que
            // AddOrderDate de Quotations: Tenancy migra antes que Wms en Program.cs, y la guarda de to_regclass deja correr la migración en una
            // base sin Tenancy; lo que quede sin zona toma UTC en el segundo INSERT. Sin marca de fuera de horario: no es un inicio que el
            // operario eligió fuera del horario. Idempotente por el NOT EXISTS.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF to_regclass('tenancy.tenants') IS NOT NULL THEN
                        INSERT INTO wms.operator_shifts (id, tenant_id, member_id, warehouse_id, schedule_shift_id, shift_name, business_day,
                                                         started_at, scheduled_ends_at, ends_at, end_kind, out_of_schedule, extended_minutes)
                        SELECT gen_random_uuid(), a.tenant_id, a.member_id, a.warehouse_id, NULL, NULL,
                               (a.shift_started_at AT TIME ZONE COALESCE(sch.time_zone, NULLIF(t.time_zone, ''), 'UTC'))::date,
                               a.shift_started_at,
                               a.shift_started_at + make_interval(mins => COALESCE(s.max_shift_minutes::int, 600)),
                               a.shift_started_at + make_interval(mins => COALESCE(s.max_shift_minutes::int, 600)),
                               'MaxDuration', false, 0
                        FROM wms.operator_availability a
                        LEFT JOIN wms.settings s ON s.tenant_id = a.tenant_id
                        LEFT JOIN wms.warehouse_shift_schedules sch ON sch.tenant_id = a.tenant_id AND sch.warehouse_id = a.warehouse_id
                        LEFT JOIN tenancy.tenants t ON t.id = a.tenant_id
                        WHERE a.state IN ('Available', 'Paused')
                          AND a.shift_started_at IS NOT NULL
                          AND a.warehouse_id IS NOT NULL
                          AND NOT EXISTS (
                              SELECT 1 FROM wms.operator_shifts o
                              WHERE o.tenant_id = a.tenant_id AND o.member_id = a.member_id AND o.ended_at IS NULL);
                    END IF;

                    INSERT INTO wms.operator_shifts (id, tenant_id, member_id, warehouse_id, schedule_shift_id, shift_name, business_day,
                                                     started_at, scheduled_ends_at, ends_at, end_kind, out_of_schedule, extended_minutes)
                    SELECT gen_random_uuid(), a.tenant_id, a.member_id, a.warehouse_id, NULL, NULL,
                           (a.shift_started_at AT TIME ZONE COALESCE(sch.time_zone, 'UTC'))::date,
                           a.shift_started_at,
                           a.shift_started_at + make_interval(mins => COALESCE(s.max_shift_minutes::int, 600)),
                           a.shift_started_at + make_interval(mins => COALESCE(s.max_shift_minutes::int, 600)),
                           'MaxDuration', false, 0
                    FROM wms.operator_availability a
                    LEFT JOIN wms.settings s ON s.tenant_id = a.tenant_id
                    LEFT JOIN wms.warehouse_shift_schedules sch ON sch.tenant_id = a.tenant_id AND sch.warehouse_id = a.warehouse_id
                    WHERE a.state IN ('Available', 'Paused')
                      AND a.shift_started_at IS NOT NULL
                      AND a.warehouse_id IS NOT NULL
                      AND NOT EXISTS (
                          SELECT 1 FROM wms.operator_shifts o
                          WHERE o.tenant_id = a.tenant_id AND o.member_id = a.member_id AND o.ended_at IS NULL);
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "operator_shifts",
                schema: "wms");
        }
    }
}
