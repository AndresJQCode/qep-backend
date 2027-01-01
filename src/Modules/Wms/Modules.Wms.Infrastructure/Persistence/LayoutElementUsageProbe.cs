using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Si borrar un conjunto de ubicaciones dejaría algo huérfano (spec 2026-12-06 §2.5). Una consulta por conjunto: cualquier fila en una tabla que
/// referencia la ubicación basta. Un saldo con existencias o reservas es una fila de <c>stock_balances</c> y una línea de tarea abierta es una de
/// <c>task_lines</c>, así que «existencias y tareas abiertas» quedan dentro de la historia: el ledger es inmutable y las FKs son <c>RESTRICT</c>
/// (<see cref="WmsDbContext.LocationReferenceForeignKeys"/> y <c>FK_handling_units_location</c>). Por eso una placa ya <c>Closed</c> también cuenta:
/// borrar la ubicación chocaría con su FK. <c>task_lines</c> y <c>adjustment_lines</c> no tienen <c>tenant_id</c>: las ubicaciones ya son del tenant.
/// </summary>
internal sealed class LayoutElementUsageProbe(WmsDbContext dbContext) : ILayoutElementUsageProbe
{
    public async Task<bool> IsInUseAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locationIds);
        if (locationIds.Count == 0)
        {
            return false;
        }

        var ids = locationIds.ToArray();
        return (await dbContext.Database.SqlQuery<bool>($"""
            SELECT (
                EXISTS (SELECT 1 FROM wms.stock_balances WHERE tenant_id = {tenantId} AND location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.handling_units WHERE tenant_id = {tenantId} AND current_location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.task_lines WHERE from_location_id = ANY({ids}) OR to_location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.stock_movements WHERE tenant_id = {tenantId} AND (from_location_id = ANY({ids}) OR to_location_id = ANY({ids})))
                OR EXISTS (SELECT 1 FROM wms.serial_units WHERE tenant_id = {tenantId} AND current_location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.reservations WHERE tenant_id = {tenantId} AND location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.adjustment_lines WHERE location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.incidents WHERE tenant_id = {tenantId} AND location_id = ANY({ids}))
                OR EXISTS (SELECT 1 FROM wms.rfid_counts WHERE tenant_id = {tenantId} AND rack_id = ANY({ids}))
            ) AS "Value"
            """).ToListAsync(cancellationToken)).Single();
    }
}
