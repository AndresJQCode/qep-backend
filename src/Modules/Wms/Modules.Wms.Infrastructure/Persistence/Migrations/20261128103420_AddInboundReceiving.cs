using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInboundReceiving : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddColumn<Guid>(
                name: "inbound_document_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "inbound_source_line_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "receipt_id",
                schema: "wms",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inbound_documents",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    supplier_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    opened_by = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbound_documents", x => x.id);
                    table.CheckConstraint("CK_inbound_documents_source_type", "source_type IN ('PurchaseOrder')");
                    table.CheckConstraint("CK_inbound_documents_status", "status IN ('Open','Closed')");
                });

            // El dominio guarda warehouse_id y owner_id como Guid y EF no los cruza con los ids de Warehousing: las FKs van a mano, con los
            // nombres que WmsDbContext.OwnerReferenceForeignKeys traduce. Sobre una tabla recién creada: no escanea nada.
            migrationBuilder.Sql(
                """
                ALTER TABLE wms.inbound_documents
                    ADD CONSTRAINT "FK_inbound_documents_warehouse" FOREIGN KEY (warehouse_id) REFERENCES wms.warehouses (id) ON DELETE RESTRICT,
                    ADD CONSTRAINT "FK_inbound_documents_owner" FOREIGN KEY (owner_id) REFERENCES wms.owners (id) ON DELETE RESTRICT;
                """);

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "wms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receiving_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.tenant_id);
                });

            migrationBuilder.CreateTable(
                name: "inbound_document_lines",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    inbound_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    expected_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    received_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    quarantined_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    damaged_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbound_document_lines", x => x.id);
                    table.CheckConstraint("CK_inbound_document_lines_quantities", "expected_qty >= 0 AND received_qty >= 0 AND quarantined_qty >= 0 AND damaged_qty >= 0");
                    table.ForeignKey(
                        name: "FK_inbound_document_lines_document",
                        column: x => x.inbound_document_id,
                        principalSchema: "wms",
                        principalTable: "inbound_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "receipts",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inbound_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    started_by = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipts", x => x.id);
                    table.CheckConstraint("CK_receipts_status", "status IN ('Counting','Confirmed','Discarded')");
                    table.ForeignKey(
                        name: "FK_receipts_document",
                        column: x => x.inbound_document_id,
                        principalSchema: "wms",
                        principalTable: "inbound_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_counts",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lot_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    expires_on = table.Column<DateOnly>(type: "date", nullable: true),
                    condition = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    lot_unknown = table.Column<bool>(type: "boolean", nullable: false),
                    delta = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    raw_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    counted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    counted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    operation_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    photo_file_ids = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_counts", x => x.id);
                    table.CheckConstraint("CK_receipt_counts_condition", "condition IN ('Good','Damaged')");
                    table.CheckConstraint("CK_receipt_counts_delta", "delta <> 0");
                    table.ForeignKey(
                        name: "FK_receipt_counts_receipt",
                        column: x => x.receipt_id,
                        principalSchema: "wms",
                        principalTable: "receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_incidents_inbound_open",
                schema: "wms",
                table: "incidents",
                columns: new[] { "tenant_id", "inbound_document_id", "type" },
                filter: "status IN ('Open','InReview') AND inbound_document_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents",
                sql: "resolution IS NULL OR resolution IN ('Accept','AcceptIntoStock','ReturnToSupplier','WriteOff','CompleteLot')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount')");

            migrationBuilder.CreateIndex(
                name: "IX_inbound_document_lines_source",
                schema: "wms",
                table: "inbound_document_lines",
                columns: new[] { "inbound_document_id", "source_line_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inbound_documents_open_source",
                schema: "wms",
                table: "inbound_documents",
                columns: new[] { "tenant_id", "source_type", "source_id" },
                unique: true,
                filter: "status = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_inbound_documents_tenant_status",
                schema: "wms",
                table: "inbound_documents",
                columns: new[] { "tenant_id", "status", "warehouse_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_counts_operation_key",
                schema: "wms",
                table: "receipt_counts",
                columns: new[] { "tenant_id", "operation_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_counts_receipt",
                schema: "wms",
                table: "receipt_counts",
                column: "receipt_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_counting",
                schema: "wms",
                table: "receipts",
                column: "inbound_document_id",
                unique: true,
                filter: "status = 'Counting'");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_document",
                schema: "wms",
                table: "receipts",
                columns: new[] { "tenant_id", "inbound_document_id" });

            // Relleno del muelle (spec T3a §12 I1): receiving_dock_id nació nulo y sin relleno en AddWarehouseReceivingLocationIds. Se
            // apunta cada bodega sin muelle a su ubicación de rol Receiving y tipo Dock (REC-01 si hay varias; nunca una virtual). Sólo escribe donde la
            // columna es nula, no toca version ni updated_at (una pantalla abierta no recibe 412 por esto) y un pod anterior sólo la lee.
            migrationBuilder.Sql(
                """
                UPDATE wms.warehouses w SET receiving_dock_id = d.id
                FROM (SELECT DISTINCT ON (warehouse_id) warehouse_id, id FROM wms.locations
                      WHERE role = 'Receiving' AND kind = 'Dock' AND NOT is_virtual
                      ORDER BY warehouse_id, (code = 'REC-01') DESC, id) d
                WHERE w.id = d.warehouse_id AND w.receiving_dock_id IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // El relleno de warehouses.receiving_dock_id no se deshace: es un dato correcto que AddWarehouseReceivingLocationIds deja nulo.
            // Este Down sólo es válido mientras no existan novedades de recepción (CK_incidents_type y CK_incidents_resolution vuelven
            // a su forma anterior) ni recepciones: no borra datos, y con filas de esos tipos el rollback fallaría. Revertir el código y
            // dejar el esquema es el camino seguro (como el Down de AddInventoryLedger).
            migrationBuilder.DropTable(
                name: "inbound_document_lines",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "receipt_counts",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "settings",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "receipts",
                schema: "wms");

            migrationBuilder.DropTable(
                name: "inbound_documents",
                schema: "wms");

            migrationBuilder.DropIndex(
                name: "IX_incidents_inbound_open",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "inbound_document_id",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "inbound_source_line_id",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "receipt_id",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_resolution",
                schema: "wms",
                table: "incidents",
                sql: "resolution IS NULL OR resolution IN ('Accept','AcceptIntoStock')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict')");
        }
    }
}
