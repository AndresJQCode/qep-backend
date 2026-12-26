using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Authorization.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteInvoicingPermissionsForSiigoRoles : Migration
    {
        // Datos, no esquema (tarjeta 511). Antes de retirar los permisos `siigo.*`, cada rol que haya quedado con uno sin su
        // equivalente de Invoicing (guardado después de GrantInvoicingPermissions) lo recibe. Sólo AGREGA al final de la lista y
        // sólo si falta: no pisa ni quita ningún permiso.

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
            // Vacío a propósito: no se sabe qué permisos agregó esta migración y cuáles ya estaban, y quitarlos todos dejaría sin
            // facturar a quien los tenía.
        }
    }
}
