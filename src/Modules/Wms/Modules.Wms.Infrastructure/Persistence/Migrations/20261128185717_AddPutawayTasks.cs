using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPutawayTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.AddColumn<List<Guid>>(
                name: "suggested_location_ids",
                schema: "wms",
                table: "task_lines",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count','Putaway')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount','LocationFull','QtyMismatch')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Aditiva y sin relleno. Este Down sólo es válido mientras no existan tareas Putaway ni novedades LocationFull o QtyMismatch:
            // los CHECK vuelven a su forma anterior y no borra datos, así que con filas de esos valores el rollback falla a propósito. Antes
            // de revertir el código hay que cerrar o cancelar las Putaway abiertas (spec T4 §5.10); revertir el código y dejar el esquema es
            // el camino seguro.
            migrationBuilder.DropCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "suggested_location_ids",
                schema: "wms",
                table: "task_lines");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tasks_type",
                schema: "wms",
                table: "tasks",
                sql: "type IN ('Move','Count')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_incidents_type",
                schema: "wms",
                table: "incidents",
                sql: "type IN ('ShortMove','LocationMismatch','UnreadableLabel','CountVariance','SyncConflict','OverReceipt','UnexpectedItem','DamagedOnReceipt','ShortReceipt','LotMissing','LateCount')");
        }
    }
}
