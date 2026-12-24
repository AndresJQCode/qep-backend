using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Authorization.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GrantInvoicingPermissions : Migration
    {
        // Datos, no esquema (spec 2026-12-15, facturación electrónica). Cada rol que tiene un permiso de Siigo recibe su equivalente de
        // Invoicing, para que nadie pierda acceso con el frontend nuevo. El Up sólo AGREGA un elemento al final de la lista, y sólo si
        // el rol no lo tiene: no pisa ni quita ningún permiso. Los roles de cada tenant (también los de fábrica sembrados) son filas.
        // El Down sí puede quitarlos: sólo corre en un rollback manual.

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_append(permissions, 'invoicing.invoice.issue') WHERE 'siigo.invoice.issue' = ANY(permissions) AND NOT ('invoicing.invoice.issue' = ANY(permissions));""");
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_append(permissions, 'invoicing.settings.manage') WHERE 'siigo.settings.manage' = ANY(permissions) AND NOT ('invoicing.settings.manage' = ANY(permissions));""");
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_append(permissions, 'invoicing.calls.read') WHERE 'siigo.calls.read' = ANY(permissions) AND NOT ('invoicing.calls.read' = ANY(permissions));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_remove(permissions, 'invoicing.calls.read') WHERE 'invoicing.calls.read' = ANY(permissions);""");
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_remove(permissions, 'invoicing.settings.manage') WHERE 'invoicing.settings.manage' = ANY(permissions);""");
            migrationBuilder.Sql("""UPDATE "authorization".roles SET permissions = array_remove(permissions, 'invoicing.invoice.issue') WHERE 'invoicing.invoice.issue' = ANY(permissions);""");
        }
    }
}
