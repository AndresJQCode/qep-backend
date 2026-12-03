using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <summary>T6a (spec 2026-11-29 §5.2, §8; plan V-12, V-15): los roles <c>Handling</c> y <c>Packing</c>, la ubicación
    /// <c>HANDLING</c> por bodega (por identidad, <c>handling_location_id</c>) y su backfill. Aditiva: un pod viejo no lee la
    /// columna y sigue creando bodegas sin <c>HANDLING</c>; <c>Warehouse.EnsureHandlingLocation</c> la crea al primer uso (V-20).</summary>
    public partial class AddPickingLocations : Migration
    {
        /// <summary>El backfill de <c>HANDLING</c>, público para que la prueba lo corra dos veces sobre el esquema migrado. Sólo
        /// nombra columnas reales de <c>wms.locations</c> (V-12: no hay <c>allows_negative</c>, la capacidad son tres columnas
        /// nulas). Idempotente: sólo toca bodegas sin <c>handling_location_id</c> y sin ninguna ubicación <c>Handling</c>
        /// (inactivas incluidas), e <c>IX_locations_handling</c> frena a un <c>Warehouse.Create</c> concurrente. El código es el
        /// primero libre entre <c>HANDLING</c>, <c>HANDLING-1</c>… contra los de la bodega. El <c>UPDATE</c> no sube
        /// <c>version</c> ni <c>updated_at</c> (precedente <c>AddInboundReceiving</c>).</summary>
        public const string HandlingBackfillSql = """
            WITH pending AS (
                SELECT w.id, w.tenant_id, w.code
                  FROM wms.warehouses w
                 WHERE w.handling_location_id IS NULL
                   AND NOT EXISTS (SELECT 1 FROM wms.locations l WHERE l.warehouse_id = w.id AND l.role = 'Handling')
            ),
            coded AS (
                SELECT p.id, p.tenant_id, p.code AS warehouse_code, free.code
                  FROM pending p
                 CROSS JOIN LATERAL (
                     SELECT CASE WHEN n = 0 THEN 'HANDLING' ELSE 'HANDLING-' || n END AS code
                       FROM generate_series(0, 10000) AS n
                      WHERE NOT EXISTS (
                          SELECT 1 FROM wms.locations l
                           WHERE l.warehouse_id = p.id
                             AND l.code = CASE WHEN n = 0 THEN 'HANDLING' ELSE 'HANDLING-' || n END)
                      ORDER BY n
                      LIMIT 1) free
            )
            INSERT INTO wms.locations
                (id, tenant_id, warehouse_id, parent_id, code, path, kind, role, is_virtual, allows_storage, allows_picking, status,
                 max_units, max_volume_m3, max_weight_kg, putaway_priority, storage_classes, version, created_at, updated_at)
            SELECT gen_random_uuid(), c.tenant_id, c.id, NULL, c.code, c.warehouse_code || '/' || c.code, 'Bin', 'Handling',
                   false, false, false, 'Active', NULL, NULL, NULL, 0, '{}', 1, now(), now()
              FROM coded c
            ON CONFLICT DO NOTHING;

            UPDATE wms.warehouses w SET handling_location_id = l.id
              FROM wms.locations l
             WHERE l.warehouse_id = w.id AND l.role = 'Handling' AND w.handling_location_id IS NULL;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_locations_role",
                schema: "wms",
                table: "locations");

            migrationBuilder.AddColumn<Guid>(
                name: "handling_location_id",
                schema: "wms",
                table: "warehouses",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_locations_handling",
                schema: "wms",
                table: "locations",
                column: "warehouse_id",
                unique: true,
                filter: "role = 'Handling'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_locations_role",
                schema: "wms",
                table: "locations",
                sql: "role IN ('Receiving','Storage','Picking','Shipping','Quarantine','Returns','Transit','Adjustment','Supplier','Customer','Handling','Packing')");

            migrationBuilder.Sql(HandlingBackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Spec §8: el Down no estrecha CK_locations_role ni borra las ubicaciones HANDLING (pueden tener saldos y movimientos
            // en el ledger inmutable); sólo quita el índice y la columna nuevos.
            migrationBuilder.DropIndex(
                name: "IX_locations_handling",
                schema: "wms",
                table: "locations");

            migrationBuilder.DropColumn(
                name: "handling_location_id",
                schema: "wms",
                table: "warehouses");
        }
    }
}
