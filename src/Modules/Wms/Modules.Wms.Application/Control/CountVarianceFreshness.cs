using System.Globalization;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Un ajuste <c>CountVariance</c> vale mientras el saldo de su clave siga siendo el que el conteo vio (decisión del owner, 2026-11-27).
/// Si cambió (un confirm que llegó tarde de un celular sin conexión, otro ajuste ya contabilizado), al aprobar o contabilizar el
/// sistema rechaza el ajuste y su <c>CountVariance</c>, pide un conteo nuevo de la misma clave (o enlaza el que ya está abierto),
/// enlaza a él las novedades que el conteo viejo verificaba, <b>guarda</b> y responde 422 <c>wms.adjustment.count_stale</c>. Es el mismo
/// patrón de <c>SyncConflict</c> en <see cref="OperatorLineRunner"/>: se confirma antes del <c>throw</c>, y como no se escribe recibo, el
/// filtro de idempotencia no lo cubre. El rechazo se audita como cualquier rechazo, con el sistema de actor y quien lo disparó en
/// <c>triggeredBy</c>. El que llama ya abrió la transacción.
/// <para>La entrada de un producto <b>no esperado</b> de un conteo por RFID (tarjeta 976) además vale sólo mientras el producto siga sin
/// existencias en toda la estantería contada: su clave es la de un slot, y lo mismo pudo entrar por otro, con otro ajuste o con un
/// movimiento. Quien contabiliza toma antes <see cref="LockRackAsync"/>, y <see cref="LockBalancesAsync"/> toma exclusivo el candado del
/// producto (<see cref="StockVariantLock"/>, tarjeta 991): un movimiento común no toma el de la estantería.</para>
/// </summary>
public sealed class CountVarianceFreshness(
    IStockReadQueries stock,
    IWarehouseTaskRepository tasks,
    IIncidentRepository incidents,
    TaskIncidentRecorder recorder,
    IWmsAuditRecorder auditRecorder,
    IWmsUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IWarehouseRepository warehouses,
    IRfidCountRepository rfidCounts)
{
    /// <summary>Para quien contabiliza la entrada de un no esperado: el candado de su estantería (<see cref="RfidCountLock"/>), <b>antes</b>
    /// que cualquier otro candado. Dos entradas del mismo producto en slots distintos bloquean saldos distintos y ninguna vería a la otra.
    /// En los demás ajustes no toma nada.</summary>
    public async Task LockRackAsync(Adjustment adjustment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        if (await RackOfUnexpectedAsync(adjustment, cancellationToken) is { } rack)
        {
            await unitOfWork.LockAsync(RfidCountLock.KeyFor(adjustment.TenantId, rack), cancellationToken);
        }
    }

    /// <summary>Si el saldo sigue siendo el del conteo, vuelve; si no, rechaza, guarda y lanza. Sin bloqueos de saldo: para el camino
    /// que sólo aprueba y para la primera mirada del que contabiliza (el conteo nuevo toma <c>count-key</c> y numeraciones, que van
    /// antes que los saldos).</summary>
    public async Task EnsureFreshAsync(Adjustment adjustment, Incident variance, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        ArgumentNullException.ThrowIfNull(variance);
        if (variance.ExpectedQty is not { } expected || CountedKeyOf(adjustment, variance) is not { } key)
        {
            return;
        }

        var atDock = await AtDockAsync(adjustment, key, cancellationToken);
        var current = await CountedOnHandAsync(adjustment.TenantId, key, atDock, cancellationToken);
        if (current != expected)
        {
            await RejectAndRecountAsync(
                adjustment, variance, key, $": había {Format(expected)} y ahora hay {Format(current)}", now, cancellationToken);
        }
        else if (await ShowedUpInTheRackAsync(
            adjustment, await RackOfUnexpectedAsync(adjustment, cancellationToken), key.VariantId, cancellationToken))
        {
            // Sin cantidades: el conteo es a ciegas.
            await RejectAndRecountAsync(adjustment, variance, key, string.Empty, now, cancellationToken);
        }
    }

    /// <summary>Después de <see cref="EnsureFreshAsync"/> y antes del ledger: bloquea los saldos que el ajuste va a tocar, en el orden
    /// del ledger, y vuelve a leer. Si en el medio se movieron, deshace (412): ya con los saldos bloqueados no se puede tomar
    /// <c>count-key</c>, así que el reintento pasa por <see cref="EnsureFreshAsync"/> y lo rechaza limpio. En la entrada de un no
    /// esperado toma antes, exclusivo, el candado del producto (<see cref="StockVariantLock"/>): espera al movimiento sin confirmar y lo ve,
    /// y el que llega después se asienta detrás.</summary>
    public async Task LockBalancesAsync(
        Adjustment adjustment,
        Incident variance,
        IReadOnlyCollection<StockKey> keysToLock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        ArgumentNullException.ThrowIfNull(variance);
        ArgumentNullException.ThrowIfNull(keysToLock);
        if (variance.ExpectedQty is not { } expected || CountedKeyOf(adjustment, variance) is not { } key)
        {
            return;
        }

        // Se bloquean también las claves que el conteo vio y el ajuste no mueve (un faltante que sólo toca lo Available deja fuera lo
        // Received): sin eso, lo Received podría cambiar entre la lectura y el movimiento. La bodega se lee antes de los saldos.
        var atDock = await AtDockAsync(adjustment, key, cancellationToken);
        var rack = await RackOfUnexpectedAsync(adjustment, cancellationToken);
        if (rack is not null)
        {
            // La fila que no existe no se puede bloquear: mientras esto se tenga, nadie mueve el producto. Antes de los saldos.
            await unitOfWork.LockAsync(StockVariantLock.KeyFor(adjustment.TenantId, key.VariantId), cancellationToken);
        }

        await stock.LockBalancesAsync(
            adjustment.TenantId, [.. keysToLock.Concat(BlindCountOnHand.KeysOf(key, atDock)).Distinct()], cancellationToken);
        if (await CountedOnHandAsync(adjustment.TenantId, key, atDock, cancellationToken) != expected
            || await ShowedUpInTheRackAsync(adjustment, rack, key.VariantId, cancellationToken))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "El saldo cambió mientras se contabilizaba el ajuste. Intenta de nuevo.");
        }
    }

    /// <summary>La clave que verificó el conteo, del sujeto de su <c>CountVariance</c>, y no de las líneas del ajuste: desde el riesgo T8 #3 un
    /// conteo del muelle ve juntos lo Available y lo Received, y su ajuste puede traer una línea por estado, o una sola que no es la clave
    /// contada. <c>null</c> si la novedad no trae ubicación o variante. El hook siempre guarda el estado de la línea del conteo en la novedad; si
    /// faltara, el respaldo es el estado de la primera línea del ajuste, que antes del riesgo 3 era la única y era la clave contada.</summary>
    private static StockKey? CountedKeyOf(Adjustment adjustment, Incident variance) =>
        variance.LocationId is { } location && variance.VariantId is { } variant
            ? new StockKey(
                variance.OwnerId.Value,
                location.Value,
                variant,
                variance.LotId?.Value,
                variance.StockStatus ?? (adjustment.Lines.Count > 0 ? adjustment.Lines[0].Status : StockStatus.Available))
            : null;

    private Task<bool> AtDockAsync(Adjustment adjustment, StockKey key, CancellationToken cancellationToken) =>
        BlindCountOnHand.AtReceivingDockAsync(warehouses, adjustment.TenantId, adjustment.WarehouseId.Value, key.LocationId, cancellationToken);

    /// <summary>Lo mismo que sumó el conteo al cerrarse (<see cref="BlindCountOnHand"/>).</summary>
    private async Task<decimal> CountedOnHandAsync(Guid tenantId, StockKey key, bool atDock, CancellationToken cancellationToken) =>
        (await BlindCountOnHand.ReadAsync(stock, tenantId, key, atDock, cancellationToken)).Values.Sum();

    // La estantería contada si el ajuste es la entrada de un no esperado; null en los demás.
    private Task<Guid?> RackOfUnexpectedAsync(Adjustment adjustment, CancellationToken cancellationToken) =>
        rfidCounts.FindRackOfUnexpectedAsync(adjustment.TenantId, adjustment.Id, cancellationToken);

    // Sólo para la entrada de un no esperado: la variante con existencias en cualquier ubicación física de la estantería, sea cual sea el
    // dueño, el lote o el estado.
    private async Task<bool> ShowedUpInTheRackAsync(
        Adjustment adjustment, Guid? rackOfUnexpected, Guid variantId, CancellationToken cancellationToken)
    {
        if (rackOfUnexpected is not { } rack)
        {
            return false;
        }

        var warehouse = await warehouses.GetAsync(adjustment.TenantId, adjustment.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(adjustment.WarehouseId.Value);
        Guid[] locations = [.. warehouse.PhysicalSubtreeOf(new LocationId(rack)).Select(location => location.Id.Value)];
        return (await stock.ListByLocationsAsync(adjustment.TenantId, locations, cancellationToken))
            .Any(balance => balance.Key.VariantId == variantId);
    }

    private async Task RejectAndRecountAsync(
        Adjustment adjustment,
        Incident variance,
        StockKey key,
        string change,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sourceNumber = variance.SourceTaskId is { } sourceId
            && (await tasks.FindNumbersAsync(adjustment.TenantId, [sourceId], cancellationToken)).TryGetValue(sourceId, out var found)
                ? found
                : "anterior";
        string NoteWith(string counted) => $"El saldo cambió desde el conteo {sourceNumber}{counted}. Se pidió un conteo nuevo.";
        var note = NoteWith(change);

        // Orden de bloqueos: count-key → el Count abierto → task-seq. Sin saldos bloqueados todavía. El conteo nuevo es de la misma clave que
        // verificó el viejo.
        var target = await recorder.LockCountTargetAsync(
            adjustment.TenantId,
            adjustment.WarehouseId.Value,
            key.OwnerId,
            key.LocationId,
            key.VariantId,
            key.LotId,
            key.Status,
            cancellationToken);

        adjustment.Reject(Guid.Empty, note, now);
        variance.RejectByAdjustment(Guid.Empty, note, now);

        string? recountNumber = null;
        if (target is not null)
        {
            var (recountId, number) = await recorder.OpenRecountAsync(variance, target, now, cancellationToken);
            recountNumber = number;
            // El recuento queda enlazado: quien contó antes no aprueba su ajuste (CountVarianceInvolvement).
            variance.LinkRecount(recountId);
            // Las novedades del conteo viejo, abiertas o ya cerradas, pasan al nuevo: la separación de funciones se deriva de ellas.
            if (variance.SourceTaskId is { } oldCount)
            {
                foreach (var verified in await incidents.ListVerifiedByAsync(adjustment.TenantId, oldCount, cancellationToken))
                {
                    verified.RelinkVerification(recountId, number, now);
                }

                // Las que el conteo viejo ya rehacía pasan al nuevo: una cadena de recuentos se lee con una sola consulta.
                foreach (var earlier in await incidents.ListRecountedByAsync(adjustment.TenantId, oldCount, cancellationToken))
                {
                    earlier.LinkRecount(recountId);
                }
            }
        }

        var changed = new Dictionary<string, string?>
        {
            ["ownerId"] = adjustment.OwnerId.Value.ToString(),
            ["number"] = adjustment.Number,
            ["note"] = adjustment.RejectNote,
            ["reason"] = "count_stale",
            ["triggeredBy"] = executionContext.SubjectId.ToString(),
        };
        if (recountNumber is not null)
        {
            changed["recountTask"] = recountNumber;
        }

        auditRecorder.Record(
            adjustment.TenantId, Guid.Empty, WmsActorType.System, AdjustmentRejected, Resources.Adjustment, adjustment.Id.ToString(), changed, now);

        // Se confirma antes del throw (como SyncConflict): sin esto el await using deshace el rechazo y el conteo nuevo.
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Guardada va completa; a quien no puede ver el saldo se le responde sin las cantidades.
        throw new WmsDomainException(
            WmsErrorCodes.AdjustmentCountStale,
            NoteWith(executionContext.HasPermission(WmsPermissions.StockRead) ? change : string.Empty));
    }

    private static string Format(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
