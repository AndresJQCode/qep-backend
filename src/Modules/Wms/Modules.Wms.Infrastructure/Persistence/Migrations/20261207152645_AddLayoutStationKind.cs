using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLayoutStationKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_layout_elements_kind",
                schema: "wms",
                table: "layout_elements");

            migrationBuilder.AddCheckConstraint(
                name: "CK_layout_elements_kind",
                schema: "wms",
                table: "layout_elements",
                sql: "kind IN ('Rack','Zone','Dock','Station')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sólo en un rollback manual: la regla de tres valores no admite las mesas de trabajo ya dibujadas.
            migrationBuilder.Sql("DELETE FROM wms.layout_elements WHERE kind = 'Station';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_layout_elements_kind",
                schema: "wms",
                table: "layout_elements");

            migrationBuilder.AddCheckConstraint(
                name: "CK_layout_elements_kind",
                schema: "wms",
                table: "layout_elements",
                sql: "kind IN ('Rack','Zone','Dock')");
        }
    }
}
