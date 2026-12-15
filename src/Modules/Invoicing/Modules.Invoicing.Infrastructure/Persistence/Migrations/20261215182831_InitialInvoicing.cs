using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Invoicing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialInvoicing : Migration
    {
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
