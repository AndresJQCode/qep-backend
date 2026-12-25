using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-25 (tarjeta 817, congelar en el cobro facturado a quién se le cuenta la venta): agrega
    /// <c>invoiced_responsible_member_id</c> y escribe en ella, en los cobros ya facturados o pagados, el responsable que tenga su proyecto al
    /// migrar. <b>No borra, no convierte ni pisa nada:</b> el único <c>UPDATE</c> sólo llena la columna recién creada y no toca
    /// <c>version</c> ni <c>updated_at</c>, así que una pantalla abierta no pierde su <c>If-Match</c>. El <c>Down</c> quita la columna.
    /// </summary>
    public partial class AddProjectChargeInvoicedResponsible : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "invoiced_responsible_member_id",
                schema: "projects",
                table: "project_charges",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE projects.project_charges AS c
                SET invoiced_responsible_member_id = p.responsible_member_id
                FROM projects.projects AS p
                WHERE p.id = c.project_id
                  AND p.tenant_id = c.tenant_id
                  AND c.status IN ('Invoiced', 'Paid')
                  AND c.invoiced_responsible_member_id IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "invoiced_responsible_member_id",
                schema: "projects",
                table: "project_charges");
        }
    }
}
