using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseShiftSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "max_shift_minutes",
                schema: "wms",
                table: "settings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)600);

            migrationBuilder.AddColumn<short>(
                name: "shift_grace_minutes",
                schema: "wms",
                table: "settings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)30);

            migrationBuilder.CreateTable(
                name: "warehouse_shift_schedules",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warehouse_shift_schedules", x => new { x.tenant_id, x.warehouse_id });
                });

            migrationBuilder.CreateTable(
                name: "warehouse_shifts",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    starts_at = table.Column<TimeOnly>(type: "time", nullable: false),
                    ends_at = table.Column<TimeOnly>(type: "time", nullable: false),
                    days = table.Column<short>(type: "smallint", nullable: false),
                    position = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warehouse_shifts", x => x.id);
                    table.CheckConstraint("CK_warehouse_shifts_days", "days BETWEEN 1 AND 127");
                    table.CheckConstraint("CK_warehouse_shifts_hours", "starts_at <> ends_at AND extract(second FROM starts_at) = 0 AND extract(second FROM ends_at) = 0");
                    table.ForeignKey(
                        name: "FK_warehouse_shifts_schedule",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalSchema: "wms",
                        principalTable: "warehouse_shift_schedules",
                        principalColumns: new[] { "tenant_id", "warehouse_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_settings_max_shift_minutes",
                schema: "wms",
                table: "settings",
                sql: "max_shift_minutes BETWEEN 60 AND 960");

            migrationBuilder.AddCheckConstraint(
                name: "CK_settings_shift_grace_minutes",
                schema: "wms",
                table: "settings",
                sql: "shift_grace_minutes BETWEEN 0 AND 120");

            migrationBuilder.CreateIndex(
                name: "IX_warehouse_shifts_tenant_id_warehouse_id",
                schema: "wms",
                table: "warehouse_shifts",
                columns: new[] { "tenant_id", "warehouse_id" });

            // Escritas a mano (ShiftModel): el dominio guarda la bodega como Guid y la clave de Warehouse es un WarehouseId, así que EF no
            // declara la FK; y el índice es de una expresión. El snapshot no conoce ninguna de las dos, así que ninguna migración futura las
            // quita. Se van con sus tablas en Down.
            migrationBuilder.AddForeignKey(
                name: "FK_warehouse_shift_schedules_warehouse",
                schema: "wms",
                table: "warehouse_shift_schedules",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX \"IX_warehouse_shifts_name\" ON wms.warehouse_shifts (tenant_id, warehouse_id, lower(name));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "warehouse_shifts",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "warehouse_shift_schedules",
                schema: "wms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_settings_max_shift_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_settings_shift_grace_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "max_shift_minutes",
                schema: "wms",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "shift_grace_minutes",
                schema: "wms",
                table: "settings");
        }
    }
}
