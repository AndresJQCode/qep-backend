using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operator_availability",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pause_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    shift_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    signal_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    signal_lost_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operator_availability", x => new { x.tenant_id, x.member_id });
                    table.CheckConstraint("CK_operator_availability_pause", "(state = 'Paused') = (pause_reason IS NOT NULL) AND (pause_reason IS NULL OR pause_reason IN ('Meal','Meeting','Break','Other','Inactivity'))");
                    table.CheckConstraint("CK_operator_availability_state", "state IN ('Available','Paused','OffShift')");
                });

            migrationBuilder.CreateTable(
                name: "operator_availability_events",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pause_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operator_availability_events", x => x.id);
                    table.CheckConstraint("CK_operator_availability_events_pause", "(state = 'Paused') = (pause_reason IS NOT NULL) AND (pause_reason IS NULL OR pause_reason IN ('Meal','Meeting','Break','Other','Inactivity'))");
                    table.CheckConstraint("CK_operator_availability_events_source", "source IN ('Operator','System')");
                    table.CheckConstraint("CK_operator_availability_events_state", "state IN ('Available','Paused','OffShift')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_operator_availability_warehouse",
                schema: "wms",
                table: "operator_availability",
                columns: new[] { "tenant_id", "warehouse_id" });

            migrationBuilder.CreateIndex(
                name: "IX_operator_availability_events_member",
                schema: "wms",
                table: "operator_availability_events",
                columns: new[] { "tenant_id", "member_id", "occurred_at" });

            // Spec 2026-11-30 §4.5: FK a la bodega, RESTRICT. A mano porque el modelo guarda la bodega como Guid y la clave de Warehouse es
            // un WarehouseId (OperatorAvailabilityModel): EF no la puede declarar, y el snapshot no la conoce, así que ninguna migración
            // futura la quita. Se va con la tabla en Down.
            migrationBuilder.AddForeignKey(
                name: "FK_operator_availability_warehouse",
                schema: "wms",
                table: "operator_availability",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "operator_availability",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "operator_availability_events",
                schema: "wms");
        }
    }
}
