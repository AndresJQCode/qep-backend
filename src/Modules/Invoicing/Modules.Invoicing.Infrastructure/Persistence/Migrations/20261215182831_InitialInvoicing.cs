using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Invoicing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialInvoicing : Migration
    {
        /// <summary>
        /// El relleno (spec 2026-12-15, CA-1): cada configuración de Siigo con empresa y con conexión viva queda asignada, en versión 1, para
        /// que nadie pierda el proveedor con el que ya factura. Sólo agrega: <c>ON CONFLICT DO NOTHING</c> (clave primaria e índice único de
        /// la conexión) no pisa una fila que ya exista, y no toca <c>siigo.settings</c>. Una configuración cuya conexión ya no existe en
        /// <c>integrations.connections</c> no se asigna: no hay con qué facturar. El guardián por <c>to_regclass</c> deja pasar una base sin
        /// los módulos de Siigo o de Integrations migrados (las migraciones de cada módulo no tienen un orden entre sí).
        /// </summary>
        public const string BackfillSql = """
            DO $$
            BEGIN
                IF to_regclass('siigo.settings') IS NOT NULL AND to_regclass('integrations.connections') IS NOT NULL THEN
                    INSERT INTO invoicing.company_providers (tenant_id, company_id, provider_key, connection_id, version, created_at, updated_at)
                    SELECT s.tenant_id, s.company_id, 'siigo', s.connection_id, 1, now(), now()
                    FROM siigo.settings s
                    WHERE s.company_id IS NOT NULL
                      AND EXISTS (
                          SELECT 1 FROM integrations.connections c
                          WHERE c.id = s.connection_id AND c.tenant_id = s.tenant_id AND c.provider_key = 'siigo')
                    ON CONFLICT DO NOTHING;
                END IF;
            END
            $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "invoicing");

            migrationBuilder.CreateTable(
                name: "company_providers",
                schema: "invoicing",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_providers", x => new { x.tenant_id, x.company_id });
                    table.CheckConstraint("CK_company_providers_pair", "(provider_key IS NULL) = (connection_id IS NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_company_providers_tenant_connection",
                schema: "invoicing",
                table: "company_providers",
                columns: new[] { "tenant_id", "connection_id" },
                unique: true);

            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_providers",
                schema: "invoicing");
        }
    }
}
