using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.3 y §2.5 (rebanada 4): todo lo que la bodega guarda de la empresa, ledger incluido. El orden es el de
/// <c>DeleteExistingWarehousesSql.Up</c>, que ya corrió en producción, más las tablas que esa migración conservaba porque no colgaban
/// de una bodega. Las cascadas son sólo las FK <c>CASCADE</c> que ya existen: ningún <c>DELETE … CASCADE</c> ni <c>TRUNCATE</c>.
/// <c>wms.inbox_messages</c> no tiene <c>tenant_id</c> y se queda.
///
/// <para><b>El ledger.</b> <c>wms.stock_movements</c> es inmutable (<c>trg_stock_movements_immutable</c>); la única excepción es la que
/// abre este purgador: en una transacción propia pone <see cref="LedgerPurgeSetting"/> con el id de la empresa
/// (<c>set_config(…, true)</c>, que muere con la transacción, también en una conexión del pool), y la función del trigger deja pasar el
/// <c>DELETE</c> de los movimientos de esa empresa y de nadie más. La excepción sólo se abre si la eliminación de la empresa está
/// pedida (<see cref="ITenantDeletionState"/>): purgar una empresa que no se está eliminando es un error del llamador. Se borra por
/// lotes commiteados sobre la tabla madre, sin soltar ni vaciar particiones, porque mezclan empresas; el lease de la eliminación no se
/// renueva, así que cada intento avanza.</para>
///
/// <para>Los archivos de la bodega (evidencia de novedades, Excel exportado) son filas de Storage: los borra su purgador.</para>
/// </summary>
internal sealed class WmsTenantDataPurger(WmsDbContext dbContext, ITenantDeletionState deletionState) : ITenantDataPurger
{
    /// <summary>
    /// El ajuste local de transacción (<c>set_config(…, true)</c>) que <c>wms.reject_ledger_mutation()</c> compara con
    /// <c>OLD.tenant_id</c>: con el id de una empresa, deja pasar sólo el <c>DELETE</c> de sus movimientos. La migración
    /// <c>AllowLedgerPurgeOnTenantDeletion</c> lo lleva literal; las pruebas del trigger usan esta constante contra la base migrada.
    /// </summary>
    internal const string LedgerPurgeSetting = "wms.tenant_deletion_purge";

    private const int LedgerBatchSize = 5_000;

    public string Source => "wms";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("wms", "adjustments"),
        new("wms", "assignment_wakeups"),
        new("wms", "balance_change_queue"),
        new("wms", "balance_checks"),
        new("wms", "document_stock_states"),
        new("wms", "equipment"),
        new("wms", "equipment_type_seeds"),
        new("wms", "equipment_types"),
        new("wms", "handling_units"),
        new("wms", "identifiers"),
        new("wms", "import_previews"),
        new("wms", "inbound_documents"),
        new("wms", "incident_events"),
        new("wms", "incidents"),
        new("wms", "intelligence_ai_requests"),
        new("wms", "inventory_event_stops"),
        new("wms", "layout_elements"),
        new("wms", "locations"),
        new("wms", "lots"),
        new("wms", "member_scopes"),
        new("wms", "operating_profile_versions"),
        new("wms", "operation_receipts"),
        new("wms", "operator_availability"),
        new("wms", "operator_availability_events"),
        new("wms", "operator_shift_extensions"),
        new("wms", "operator_shifts"),
        new("wms", "outbound_orders"),
        new("wms", "outbound_rules"),
        new("wms", "owners"),
        new("wms", "receipt_counts"),
        new("wms", "receipts"),
        new("wms", "relocation_proposals"),
        new("wms", "reservations"),
        new("wms", "serial_units"),
        new("wms", "settings"),
        new("wms", "stock_balances"),
        new("wms", "stock_movements"),
        new("wms", "task_assignment_modes"),
        new("wms", "task_dependencies"),
        new("wms", "task_events"),
        new("wms", "tasks"),
        new("wms", "units_of_measure"),
        new("wms", "uom_conversions"),
        new("wms", "variant_profiles"),
        new("wms", "warehouse_layouts"),
        new("wms", "warehouse_shift_schedules"),
        new("wms", "warehouse_shifts"),
        new("wms", "warehouses"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de la bodega.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (!await deletionState.IsDeletionRequestedAsync(tenantId, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Tenant {tenantId} has no deletion request: the stock ledger is only opened for a tenant being deleted.");
        }

        // 1. El ledger primero: tiene FK RESTRICT a locations, owners, lots y serial_units.
        var rows = await PurgeLedgerAsync(tenantId, cancellationToken);

        // 2. Las colas de saldos.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.balance_change_queue WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.balance_checks WHERE tenant_id = {tenantId}", cancellationToken);

        // 3. task_events → tasks es RESTRICT; task_lines y task_dependencies caen en cascada con la tarea.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.task_events WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.tasks WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.task_dependencies WHERE tenant_id = {tenantId}", cancellationToken);

        // 4. Novedades en una sentencia: la FK a su padre se revisa al final. incident_events e incident_evidence caen en cascada.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.incidents WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.incident_events WHERE tenant_id = {tenantId}", cancellationToken);

        // 5. Entrada: conteos → recepciones → documentos (cascada a sus líneas).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.receipt_counts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.receipts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.inbound_documents WHERE tenant_id = {tenantId}", cancellationToken);

        // 6. Salida: pedidos (cascada a sus líneas) → reglas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.outbound_orders WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.outbound_rules WHERE tenant_id = {tenantId}", cancellationToken);

        // 7. Reservas → saldos → ajustes (cascada a sus líneas) → series → placas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.reservations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.stock_balances WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.adjustments WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.serial_units WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.handling_units WHERE tenant_id = {tenantId}", cancellationToken);

        // 8. Lo que no cuelga de otra tabla de la empresa, o sólo en cascada.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.document_stock_states WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.import_previews WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.member_scopes WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.assignment_wakeups WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operation_receipts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operator_availability_events WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operator_availability WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operator_shifts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operator_shift_extensions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.warehouse_shift_schedules WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.warehouse_shifts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.relocation_proposals WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.warehouse_layouts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.layout_elements WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.equipment WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.equipment_types WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.equipment_type_seeds WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.intelligence_ai_requests WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.operating_profile_versions WHERE tenant_id = {tenantId}", cancellationToken);

        // 9. Ubicaciones en una sentencia (la FK a su padre se revisa al final) → bodegas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.locations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.warehouses WHERE tenant_id = {tenantId}", cancellationToken);

        // 10. Catálogo logístico, ajustes (cascada a task_assignment_modes) y los dueños al final: lots, serial_units, reservations,
        // adjustments, tasks, incidents, handling_units, inbound_documents y outbound_orders los referencian con RESTRICT.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.lots WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.uom_conversions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.variant_profiles WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.units_of_measure WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.identifiers WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.task_assignment_modes WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.inventory_event_stops WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM wms.owners WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }

    /// <summary>
    /// Los movimientos de la empresa por lotes, cada uno en su transacción con la excepción del ledger abierta sólo para ella. Sigue
    /// hasta que un lote borra 0 filas. Por fila sobre la tabla madre: ninguna partición se suelta ni se vacía.
    /// </summary>
    private async Task<int> PurgeLedgerAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;
        while (true)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            // set_config(…, true) es SET LOCAL: el ajuste muere con esta transacción. El Guid en formato D es el uuid::text.
            await dbContext.Database.ExecuteSqlAsync(
                $"SELECT set_config({LedgerPurgeSetting}, {tenantId.ToString("D")}, true)", cancellationToken);
            var deleted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM wms.stock_movements
                WHERE (id, occurred_at) IN (
                    SELECT id, occurred_at FROM wms.stock_movements WHERE tenant_id = {tenantId} LIMIT {LedgerBatchSize})
                """,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (deleted == 0)
            {
                return rows;
            }

            rows += deleted;
        }
    }
}
