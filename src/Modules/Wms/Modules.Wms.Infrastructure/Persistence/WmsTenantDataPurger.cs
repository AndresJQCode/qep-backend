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

    /// <summary>Filas por sentencia en el resto de las tablas (tarjeta gXTzsqKn, caso 2). Interno del purgador, como el del ledger: el repo
    /// no saca estos topes de configuración; las pruebas los achican por el constructor interno.</summary>
    private const int TableBatchSize = 5_000;

    private readonly int _tableBatchSize = TableBatchSize;
    private readonly int _ledgerBatchSize = LedgerBatchSize;

    /// <summary>Sólo para las pruebas: lotes chicos para que unas pocas filas den varios lotes. El contenedor usa el constructor primario.</summary>
    internal WmsTenantDataPurger(WmsDbContext dbContext, ITenantDeletionState deletionState, int tableBatchSize, int ledgerBatchSize)
        : this(dbContext, deletionState)
    {
        _tableBatchSize = tableBatchSize;
        _ledgerBatchSize = ledgerBatchSize;
    }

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
        new("wms", "rfid_counts"),
        new("wms", "rfid_tags"),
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

        // Tarjeta gXTzsqKn, caso 2: cada tabla se borra por lotes de _tableBatchSize filas, cada lote en su propia sentencia (autocommit, como
        // antes cada tabla), así que ninguna sentencia retiene ni arrastra más que un lote, ninguna choca con el timeout por defecto de
        // Npgsql (30 s) en una empresa grande, y una purga cortada a mitad se retoma en la siguiente llamada sin dejar filas. El orden de
        // las tablas es el de siempre, el de las FK.

        // 2. Las colas de saldos.
        rows += await DeleteInBatchesAsync("balance_change_queue", tenantId, ["tenant_id", "owner_id", "warehouse_id", "variant_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("balance_checks", tenantId, ["id"], cancellationToken);

        // 3. task_events → tasks es RESTRICT; task_lines y task_dependencies caen en cascada con la tarea (el lote de tareas acota lo que
        // arrastra la cascada).
        rows += await DeleteInBatchesAsync("task_events", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("tasks", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("task_dependencies", tenantId, ["task_id", "depends_on_task_id"], cancellationToken);

        // 4. Novedades hojas primero (parent_incident_id): cada lote respeta la FK a su padre. incident_events e incident_evidence caen en
        // cascada.
        rows += await DeleteLeavesFirstAsync("incidents", "parent_incident_id", tenantId, cancellationToken);
        rows += await DeleteInBatchesAsync("incident_events", tenantId, ["id"], cancellationToken);

        // 5. Entrada: conteos → recepciones → documentos (cascada a sus líneas).
        rows += await DeleteInBatchesAsync("receipt_counts", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("receipts", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("inbound_documents", tenantId, ["id"], cancellationToken);

        // 6. Salida: pedidos (cascada a sus líneas) → reglas.
        rows += await DeleteInBatchesAsync("outbound_orders", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("outbound_rules", tenantId, ["tenant_id", "source"], cancellationToken);

        // 7. Reservas → saldos → ajustes (cascada a sus líneas) → series → placas.
        rows += await DeleteInBatchesAsync("reservations", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("stock_balances", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("adjustments", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("serial_units", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("handling_units", tenantId, ["id"], cancellationToken);

        // 8. Lo que no cuelga de otra tabla de la empresa, o sólo en cascada.
        rows += await DeleteInBatchesAsync("document_stock_states", tenantId, ["tenant_id", "document_type", "document_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("import_previews", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("member_scopes", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("assignment_wakeups", tenantId, ["tenant_id", "warehouse_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("operation_receipts", tenantId, ["tenant_id", "idempotency_key"], cancellationToken);
        rows += await DeleteInBatchesAsync("operator_availability_events", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("operator_availability", tenantId, ["tenant_id", "member_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("operator_shifts", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("operator_shift_extensions", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("warehouse_shift_schedules", tenantId, ["tenant_id", "warehouse_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("warehouse_shifts", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("relocation_proposals", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("warehouse_layouts", tenantId, ["warehouse_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("layout_elements", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("equipment", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("equipment_types", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("equipment_type_seeds", tenantId, ["tenant_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("intelligence_ai_requests", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("operating_profile_versions", tenantId, ["id"], cancellationToken);

        // Los conteos por RFID (sus líneas caen en cascada) antes de las ubicaciones y las bodegas, que referencian con RESTRICT.
        rows += await DeleteInBatchesAsync("rfid_counts", tenantId, ["id"], cancellationToken);

        // 9. Ubicaciones hojas primero (parent_id) → bodegas.
        rows += await DeleteLeavesFirstAsync("locations", "parent_id", tenantId, cancellationToken);
        rows += await DeleteInBatchesAsync("warehouses", tenantId, ["id"], cancellationToken);

        // 10. Catálogo logístico, ajustes (cascada a task_assignment_modes) y los dueños al final: lots, serial_units, reservations,
        // adjustments, tasks, incidents, handling_units, inbound_documents y outbound_orders los referencian con RESTRICT.
        rows += await DeleteInBatchesAsync("lots", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("uom_conversions", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("variant_profiles", tenantId, ["tenant_id", "variant_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("units_of_measure", tenantId, ["tenant_id", "code"], cancellationToken);
        rows += await DeleteInBatchesAsync("identifiers", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("rfid_tags", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("settings", tenantId, ["tenant_id"], cancellationToken);
        rows += await DeleteInBatchesAsync("task_assignment_modes", tenantId, ["tenant_id", "task_type"], cancellationToken);
        rows += await DeleteInBatchesAsync("inventory_event_stops", tenantId, ["id"], cancellationToken);
        rows += await DeleteInBatchesAsync("owners", tenantId, ["id"], cancellationToken);

        return rows;
    }

    /// <summary>
    /// Borra de <c>wms.&lt;table&gt;</c> las filas de la empresa de a <see cref="_tableBatchSize"/>, una sentencia por lote, hasta que un
    /// lote sale incompleto. <paramref name="keyColumns"/> es la clave primaria de la tabla (compuesta donde la hay). Los nombres de tabla
    /// y de columna son constantes de este archivo; sólo la empresa y el tamaño del lote viajan como parámetros.
    /// </summary>
    private async Task<int> DeleteInBatchesAsync(string table, Guid tenantId, string[] keyColumns, CancellationToken cancellationToken)
    {
        var key = string.Join(", ", keyColumns);
        var sql = $"DELETE FROM wms.{table} WHERE ({key}) IN (SELECT {key} FROM wms.{table} WHERE tenant_id = {{0}} LIMIT {{1}})";
        var total = 0;
        int deleted;
        do
        {
            deleted = await dbContext.Database.ExecuteSqlRawAsync(sql, [tenantId, _tableBatchSize], cancellationToken);
            total += deleted;
        }
        while (deleted == _tableBatchSize);

        return total;
    }

    /// <summary>
    /// Una tabla autorreferenciada (<c>locations.parent_id</c>, <c>incidents.parent_incident_id</c>): cada lote toma sólo hojas, filas a
    /// las que ya nadie de la tabla apunta, así que la FK <c>RESTRICT</c> del padre nunca se viola; al borrarlas, sus padres pasan a ser
    /// hojas y entran en el lote siguiente. Se repite hasta que no queda ninguna hoja (una jerarquía de cualquier profundidad).
    /// </summary>
    private async Task<int> DeleteLeavesFirstAsync(string table, string parentColumn, Guid tenantId, CancellationToken cancellationToken)
    {
        var sql = $$"""
            DELETE FROM wms.{{table}} WHERE id IN (
                SELECT r.id FROM wms.{{table}} r
                WHERE r.tenant_id = {0}
                  AND NOT EXISTS (SELECT 1 FROM wms.{{table}} child WHERE child.{{parentColumn}} = r.id)
                LIMIT {1})
            """;
        var total = 0;
        int deleted;
        do
        {
            deleted = await dbContext.Database.ExecuteSqlRawAsync(sql, [tenantId, _tableBatchSize], cancellationToken);
            total += deleted;
        }
        while (deleted > 0);

        return total;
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
                    SELECT id, occurred_at FROM wms.stock_movements WHERE tenant_id = {tenantId} LIMIT {_ledgerBatchSize})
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
