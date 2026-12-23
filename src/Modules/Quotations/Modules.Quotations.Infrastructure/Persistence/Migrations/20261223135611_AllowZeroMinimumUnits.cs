using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowZeroMinimumUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_quotation_settings_minimum_units",
                schema: "quotations",
                table: "tenant_quotation_settings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_quotation_settings_minimum_units",
                schema: "quotations",
                table: "tenant_quotation_settings",
                sql: "minimum_units >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tenant_quotation_settings_minimum_units",
                schema: "quotations",
                table: "tenant_quotation_settings");

            // El CHECK anterior no admite 0: los ceros guardados suben a 1 antes de restaurarlo. Sólo corre en un rollback.
            migrationBuilder.Sql(
                "UPDATE quotations.tenant_quotation_settings SET minimum_units = 1 WHERE minimum_units = 0;");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenant_quotation_settings_minimum_units",
                schema: "quotations",
                table: "tenant_quotation_settings",
                sql: "minimum_units >= 1");
        }
    }
}
