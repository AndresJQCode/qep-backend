using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Realtime;
using Npgsql;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El único escritor de movimientos y saldos. Valida el lote entero antes de escribir nada, escribe los saldos por SQL en el orden de
/// <see cref="StockKeyComparer"/> y deja los movimientos rastreados: quien llama confirma con <c>IWmsUnitOfWork.SaveChangesAsync</c>,
/// así saldos, movimientos, recibo y auditoría commitean o se revierten juntos.
/// </summary>
internal sealed class InventoryLedger(
    WmsDbContext dbContext,
    IWmsUnitOfWork unitOfWork,
    IWarehouseRepository warehouses,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    IBalanceChangeQueue balanceChanges,
    WmsStockMovedBuffer stockMoved,
    IServiceScopeFactory scopeFactory,
    WmsMetrics metrics,
    IClock clock) : IInventoryLedger
{
    private const string NotEnoughStockMessage = "No hay suficiente saldo en la ubicación de origen.";
    private const string ReservedStockMessage = "Parte de ese saldo está reservado por otra demanda.";

    public async Task<LedgerPosting> PostAsync(LedgerBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("InventoryLedger.PostAsync requires the transaction from BeginTransactionAsync.");
        }

        var tenantId = batch.TenantId;
        var locations = await LoadLocationsAsync(batch, cancellationToken);
        var variants = await LoadVariantRulesAsync(batch, cancellationToken);
        var now = clock.UtcNow;
        foreach (var entry in batch.Entries)
        {
            LedgerEntryRules.Validate(
                entry, variants[entry.From.VariantId], locations[entry.From.LocationId], locations[entry.To.LocationId], now);
        }

        foreach (var shift in batch.ReservationShifts)
        {
            LedgerEntryRules.ValidateShift(shift, variants[shift.Key.VariantId], locations[shift.Key.LocationId]);
        }

        var carried = await LoadCarriedReservationsAsync(batch, locations, cancellationToken);
        var lotsById = await LoadLotsAsync(batch, cancellationToken);

        // Un lote recién creado en esta transacción sigue sólo en el rastreador, y la FK del saldo lo busca en la base.
        if (dbContext.ChangeTracker.Entries<Lot>().Any(entry => entry.State == EntityState.Added))
        {
            await unitOfWork.FlushAsync(cancellationToken);
        }

        // Spec T7 §5.3.2 (§7): las placas del lote, por id, antes que cualquier saldo.
        var units = await LockHandlingUnitsAsync(batch, cancellationToken);

        // Spec serie §5.3 y §5.4: las series del lote, por id, después de las placas y antes que reservas y saldos; verificadas contra el
        // origen de su entrada, con las de una placa que viaja entera ya asignadas. Sin series en el lote no se toca serial_units.
        var serials = await LockAndResolveSerialsAsync(batch, variants, locations, cancellationToken);

        // Tarjeta 991: el candado de cada producto, compartido, antes que los saldos (StockVariantLock). Quien contabiliza la entrada de un
        // no esperado lo toma exclusivo y así ningún movimiento confirma entre su última comprobación y su asiento.
        await unitOfWork.LockAllSharedAsync(StockVariantLock.KeysFor(tenantId, variants.Keys), cancellationToken);

        if (carried.Count > 0)
        {
            await LockAndRevalidateCarriedAsync(batch, carried, locations, cancellationToken);
        }

        // Movimientos y apartados en una sola pasada, en el orden de StockKeyComparer: no hay otro orden de bloqueo (D-11).
        var saleDebitKeys = SaleDebitKeys(batch);
        foreach (var (key, delta, reservedDelta) in LedgerDeltas.NetWithReservations(batch.Entries, batch.ReservationShifts))
        {
            await ApplyDeltaAsync(
                tenantId, key, delta, reservedDelta, locations[key.LocationId], lotsById, saleDebitKeys.Contains(key), cancellationToken);
        }

        if (units.Count > 0)
        {
            var stocked = await EnsureOneLocationPerUnitAsync(tenantId, units, cancellationToken);

            // Regla 3 de §16.2 (revisión T7a #8): una placa Active que el lote dejó sin saldo (un reverso del Pack que la llenó) se cierra en la
            // misma transacción. Una Building vacía sigue abierta: el empacador la abrió para llenarla.
            foreach (var unit in units.Values.Where(unit => unit.Status == HandlingUnitStatus.Active && !stocked.Contains(unit.Id)))
            {
                unit.CloseWhenEmpty(now);
            }
        }

        var rests = MoveCarriedReservations(batch, carried, locations);

        // §5.1: un movimiento de cantidad 1 por serie, contiguos y en el orden de las series de su entrada; sin series, uno por entrada.
        var movements = batch.Entries
            .SelectMany((entry, index) => serials.ByEntry[index].Count == 0
                ? [ToMovement(batch, entry, entry.Quantity, entry.Captured, null, now)]
                : serials.ByEntry[index].Select(serial => ToMovement(
                    batch, entry, 1m, serials.ByEntry[index].Count == 1 ? entry.Captured : null, serial.Id, now)))
            .ToArray();
        dbContext.Set<StockMovement>().AddRange(movements);

        // Spec 2026-12-07 §2.1: igual que la cola de saldos, el ledger sólo anota lo que ya tiene en memoria (las ubicaciones y las placas que
        // bloqueó, sin consultas nuevas) y la unidad de trabajo lo avisa al commit. Un escritor de movimientos fuera de este método quedaría
        // mudo sin error.
        stockMoved.Stage(movements.Select(movement => new StagedStockMovement(
            tenantId,
            movement.Id,
            movement.Reason,
            locations[movement.FromLocationId].WarehouseId,
            movement.FromLocationId,
            locations[movement.FromLocationId].IsVirtual,
            CodeOf(units, movement.FromHandlingUnitId),
            locations[movement.ToLocationId].WarehouseId,
            movement.ToLocationId,
            locations[movement.ToLocationId].IsVirtual,
            CodeOf(units, movement.ToHandlingUnitId),
            movement.OccurredAt)));
        for (var index = 0; index < batch.Entries.Count; index++)
        {
            var entry = batch.Entries[index];
            foreach (var serial in serials.ByEntry[index])
            {
                serial.MoveTo(entry.To.LocationId, entry.To.Status, entry.To.HandlingUnitId);
            }
        }

        // Se anotan y no se encolan acá: la cola es el último bloqueo de la transacción y la toma la unidad de trabajo al guardar, en un
        // solo INSERT ordenado (S26). Encolar al final de cada llamada retenía la fila entre una llamada y la siguiente de la misma
        // transacción, y quien ya tenía los saldos de la segunda formaba un ciclo (40P01, spec T5 §6.6).
        var changed = batch.Entries
            .SelectMany(entry => new[] { entry.From, entry.To })
            .Concat(batch.ReservationShifts.Select(shift => shift.Key))
            .Select(key => new BalanceChangeKey(tenantId, key.OwnerId, locations[key.LocationId].WarehouseId, key.VariantId))
            .ToHashSet();
        balanceChanges.Stage(changed);

        foreach (var reason in batch.Entries.GroupBy(entry => entry.Reason))
        {
            metrics.RecordMovements(reason.Key, reason.Count());
        }

        return new LedgerPosting(batch.BatchId, movements.Select(movement => movement.Id).ToArray(), rests);
    }

    private static string? CodeOf(IReadOnlyDictionary<Guid, HandlingUnit> units, Guid? unitId) =>
        unitId is { } id && units.TryGetValue(id, out var unit) ? unit.Code : null;

    // Inventario básico §5.5: el saldo negativo se da por motivo y no por ubicación. Sólo una salida por venta (Ship con documento Order o
    // PosSale) puede dejar bajo cero el saldo de su origen; un Move o un Putaway desde ahí sigue frenado por DebitAsync. Una clave que
    // además recibe en el mismo lote queda fuera: su delta neto ya no es una salida por venta.
    private static HashSet<StockKey> SaleDebitKeys(LedgerBatch batch)
    {
        var receiving = batch.Entries.Select(entry => entry.To).ToHashSet();
        return batch.Entries
            .GroupBy(entry => entry.From)
            .Where(group => !receiving.Contains(group.Key) && group.All(IsSaleDebit))
            .Select(group => group.Key)
            .ToHashSet();
    }

    private static bool IsSaleDebit(LedgerEntry entry) =>
        entry.Reason == MovementReason.Ship
        && entry.Document?.Type is InventoryDocumentTypes.Order or InventoryDocumentTypes.PosSale;

    // Spec T7 §5.3.2 y §5.3.4: toda placa del lote se bloquea por id ascendente (quien llama pudo tomarlas antes: es idempotente dentro de
    // la transacción) y se carga rastreada, así que una placa que quien llama movió (MoveTo) se ve con su ubicación nueva aunque no se
    // haya enviado. Una placa que no existe en el tenant es 422 wms.handling_unit.invalid; una cerrada no recibe nada.
    private async Task<IReadOnlyDictionary<Guid, HandlingUnit>> LockHandlingUnitsAsync(LedgerBatch batch, CancellationToken ct)
    {
        var ids = batch.Entries.SelectMany(entry => new[] { entry.From.HandlingUnitId, entry.To.HandlingUnitId })
            .Concat(batch.ReservationShifts.Select(shift => shift.Key.HandlingUnitId))
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .Order()
            .ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, HandlingUnit>();
        }

        // Una placa abierta en esta transacción sigue sólo en el rastreador: el FOR UPDATE y la FK del saldo la buscan en la base.
        if (dbContext.ChangeTracker.Entries<HandlingUnit>().Any(entry => entry.State == EntityState.Added))
        {
            await unitOfWork.FlushAsync(ct);
        }

        var tenantId = batch.TenantId;
        await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM wms.handling_units WHERE tenant_id = {tenantId} AND id = ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        var units = await dbContext.Set<HandlingUnit>()
            .Where(unit => unit.TenantId == tenantId && ids.Contains(unit.Id))
            .ToDictionaryAsync(unit => unit.Id, ct);
        if (ids.Any(id => !units.ContainsKey(id)))
        {
            throw new WmsDomainException(WmsErrorCodes.HandlingUnitInvalid, "Esa placa no existe.");
        }

        var receiving = batch.Entries.Where(entry => entry.To.HandlingUnitId is not null).Select(entry => entry.To.HandlingUnitId!.Value)
            .Concat(batch.ReservationShifts.Where(shift => shift.Quantity > 0m && shift.Key.HandlingUnitId is not null)
                .Select(shift => shift.Key.HandlingUnitId!.Value));
        if (receiving.Any(id => units[id].Status == HandlingUnitStatus.Closed))
        {
            throw new WmsDomainException(WmsErrorCodes.HandlingUnitClosed, "Esa placa está cerrada y vacía: abre otra.");
        }

        return units;
    }

    // Spec T7 §5.3.3: al final del lote, ninguna placa del lote puede tener saldo distinto de cero fuera de su current_location_id (lo que
    // también impide tenerlo en dos ubicaciones). Lee los saldos que este lote acaba de escribir, en la misma transacción.
    private async Task<HashSet<Guid>> EnsureOneLocationPerUnitAsync(
        Guid tenantId, IReadOnlyDictionary<Guid, HandlingUnit> units, CancellationToken ct)
    {
        var ids = units.Keys.ToArray();
        var located = await dbContext.Database.SqlQuery<UnitLocationRow>(
            $"""
            SELECT DISTINCT handling_unit_id AS "HandlingUnitId", location_id AS "LocationId"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND handling_unit_id = ANY({ids}) AND on_hand <> 0
            """).ToListAsync(ct);
        foreach (var row in located.Where(row => units[row.HandlingUnitId].CurrentLocationId != row.LocationId))
        {
            throw new HandlingUnitSplitLocationException(units[row.HandlingUnitId].Code);
        }

        return [.. located.Select(row => row.HandlingUnitId)];
    }

    private async Task<Dictionary<Guid, LedgerLocationInfo>> LoadLocationsAsync(LedgerBatch batch, CancellationToken ct)
    {
        var infos = new Dictionary<Guid, LedgerLocationInfo>();
        var ids = batch.Entries.SelectMany(entry => new[] { entry.From.LocationId, entry.To.LocationId })
            .Concat(batch.ReservationShifts.Select(shift => shift.Key.LocationId))
            .Distinct();
        foreach (var id in ids)
        {
            var location = await warehouses.GetLocationAsync(batch.TenantId, new LocationId(id), ct)
                ?? throw new ResourceNotFoundException(WmsErrorCodes.LocationNotFound, $"Location '{id}' was not found.");
            infos[id] = new LedgerLocationInfo(
                id,
                location.WarehouseId.Value,
                location.Code,
                location.AllowsNegative,
                location.Status == LocationStatus.Blocked,
                location.Status == LocationStatus.Counting,
                location.IsVirtual);
        }

        return infos;
    }

    private async Task<Dictionary<Guid, LedgerVariantRules>> LoadVariantRulesAsync(LedgerBatch batch, CancellationToken ct)
    {
        var rules = new Dictionary<Guid, LedgerVariantRules>();
        foreach (var variantId in batch.Entries.Select(entry => entry.From.VariantId)
            .Concat(batch.ReservationShifts.Select(shift => shift.Key.VariantId)).Distinct())
        {
            var profile = await profiles.FindAsync(batch.TenantId, variantId, ct)
                ?? await CreateDefaultProfileAsync(batch.TenantId, variantId, ct);

            // TryAdd y no ToDictionary: el índice distingue mayúsculas y este diccionario no, y dos códigos que difieren sólo en eso no
            // pueden convertir cualquier movimiento de la variante en un 500. El dominio ya los rechaza; esto es por si entran por SQL.
            var factors = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var conversion in profile.Conversions)
            {
                factors.TryAdd(conversion.Code, conversion.Factor);
            }

            rules[variantId] = new LedgerVariantRules(profile.BaseUom.Value, profile.BaseUomPrecision, profile.Tracking, factors);
        }

        return rules;
    }

    // En un scope y una transacción propios, como IWmsProvisioner: el perfil por defecto no depende del movimiento, y guardarlo aparte
    // es lo que permite recargar. Dentro de la transacción del lote, perder la carrera (412) sólo se vería al confirmar, con los saldos
    // ya escritos y nada que reintentar. Aquí la perdedora relee y encuentra el perfil de la otra petición, que ya commiteó.
    // Invariante: quien llama no puede tener sin confirmar una escritura de perfil o identificador antes de PostAsync. Este scope
    // esperaría esa fila mientras quien llama espera a este scope, y PostgreSQL no ve ese ciclo: termina en el timeout del comando.
    private async Task<VariantLogisticsProfile> CreateDefaultProfileAsync(Guid tenantId, Guid variantId, CancellationToken ct)
    {
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<IVariantProfileRepository>().GetOrCreateDefaultAsync(tenantId, variantId, ct);
                await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(ct);
            }
            catch (RequestConcurrencyException)
            {
                // Otra petición lo creó primero: se relee abajo.
            }
        }

        return await profiles.FindAsync(tenantId, variantId, ct)
            ?? throw new InvalidOperationException($"The default profile of variant '{variantId}' was saved but cannot be read.");
    }

    private async Task<IReadOnlyDictionary<Guid, Lot>> LoadLotsAsync(LedgerBatch batch, CancellationToken ct)
    {
        var ids = batch.Entries.Where(entry => entry.From.LotId is not null).Select(entry => entry.From.LotId!.Value)
            .Concat(batch.ReservationShifts.Where(shift => shift.Key.LotId is not null).Select(shift => shift.Key.LotId!.Value))
            .ToHashSet();
        var found = await lots.GetManyAsync(batch.TenantId, ids, ct);

        // El lote tiene que ser de esa variante y ese dueño: su FK sólo prueba que existe, y un saldo con el lote de otra variante
        // quedaría escrito sin error.
        var keys = batch.Entries.Select(entry => entry.From).Concat(batch.ReservationShifts.Select(shift => shift.Key));
        foreach (var key in keys.Where(key => key.LotId is not null))
        {
            if (!found.TryGetValue(key.LotId!.Value, out var lot)
                || lot.VariantId != key.VariantId
                || lot.OwnerId != key.OwnerId)
            {
                throw new ResourceNotFoundException(WmsErrorCodes.LotNotFound, $"Lot '{key.LotId}' was not found.");
            }
        }

        return found;
    }

    // Spec serie §5.3: el candado. Las series nuevas se envían (la FK del movimiento y el FOR UPDATE las buscan en la base), se bloquean por
    // id ascendente las nombradas y las de cada placa que viaja entera, y se releen ya bloqueadas: una fila que quien llama leyó antes (para
    // resolver los textos) se suelta del rastreador para no quedarse con su foto vieja. Sólo el ledger bloquea series, así que ningún camino
    // las toma en otro orden.
    private async Task<SerialResolution> LockAndResolveSerialsAsync(
        LedgerBatch batch,
        Dictionary<Guid, LedgerVariantRules> variants,
        Dictionary<Guid, LedgerLocationInfo> locations,
        CancellationToken ct)
    {
        var named = batch.Entries.SelectMany(entry => entry.SerialUnitIds).ToArray();
        var expanding = batch.Entries
            .Where(entry => entry.SerialUnitIds.Count == 0 && variants[entry.From.VariantId].Tracking == TrackingPolicy.Serial)
            .ToArray();
        if (named.Length == 0 && expanding.Length == 0)
        {
            return SerialResolution.None(batch.Entries.Count);
        }

        if (dbContext.ChangeTracker.Entries<SerialUnit>().Any(entry => entry.State == EntityState.Added))
        {
            await unitOfWork.FlushAsync(ct);
        }

        foreach (var stale in dbContext.ChangeTracker.Entries<SerialUnit>().Where(entry => entry.State == EntityState.Unchanged).ToArray())
        {
            stale.State = EntityState.Detached;
        }

        var tenantId = batch.TenantId;
        var ids = named.Distinct().ToArray();
        // EnsureSerials ya exige placa en el origen de una entrada sin series.
        var placas = expanding.Select(entry => entry.From.HandlingUnitId!.Value).Distinct().ToArray();
        await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM wms.serial_units
            WHERE tenant_id = {tenantId} AND (id = ANY({ids}) OR handling_unit_id = ANY({placas}))
            ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        var units = await dbContext.Set<SerialUnit>()
            .Where(unit => unit.TenantId == tenantId
                && (ids.Contains(unit.Id) || (unit.HandlingUnitId != null && placas.Contains(unit.HandlingUnitId.Value))))
            .ToDictionaryAsync(unit => unit.Id, ct);
        if (ids.Any(id => !units.ContainsKey(id)))
        {
            throw new WmsDomainException(WmsErrorCodes.SerialUnknown, "Esa serie no existe en el inventario.");
        }

        if (ids.Length != named.Length)
        {
            var repeated = named.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => units[group.Key].Serial).ToArray();
            throw new SerialException(WmsErrorCodes.SerialDuplicate, "La misma serie va dos veces en la operación.", repeated);
        }

        var byEntry = new IReadOnlyList<SerialUnit>[batch.Entries.Count];
        await VerifyNamedAsync(batch, units, locations, byEntry, ct);
        ExpandWholePlacas(batch, units, byEntry, variants);
        return new SerialResolution(byEntry);
    }

    // §5.3.2 y §5.3.3: cada serie nombrada es de la variante de su entrada y está en su origen (dueño, ubicación, estado y placa). La única
    // excepción es la re-entrada: una entrada Receipt o Adjustment desde una ubicación virtual acepta una serie que está en una ubicación de
    // re-entrada (SUPPLIER, CUSTOMER o ADJUSTMENT de cualquier bodega) y le da el dueño de la entrada; si está en una física, ya está en stock.
    private async Task VerifyNamedAsync(
        LedgerBatch batch,
        Dictionary<Guid, SerialUnit> units,
        Dictionary<Guid, LedgerLocationInfo> locations,
        IReadOnlyList<SerialUnit>[] byEntry,
        CancellationToken ct)
    {
        var reentry = await new SerialUnitRepository(dbContext).ReentryLocationsAsync(
            batch.TenantId, [.. units.Values.Select(unit => unit.CurrentLocationId).Distinct()], ct);
        var failures = new List<(string Code, string Serial)>();
        for (var index = 0; index < batch.Entries.Count; index++)
        {
            var entry = batch.Entries[index];
            var entered = entry.Reason is MovementReason.Receipt or MovementReason.Adjustment && locations[entry.From.LocationId].AllowsNegative;
            byEntry[index] = [.. entry.SerialUnitIds.Select(id => units[id])];
            foreach (var unit in byEntry[index])
            {
                if (unit.VariantId != entry.From.VariantId)
                {
                    failures.Add((WmsErrorCodes.SerialNotAtLocation, unit.Serial));
                }
                else if (IsAt(unit, entry.From))
                {
                    continue;
                }
                else if (entered && reentry.Contains(unit.CurrentLocationId))
                {
                    unit.Reenter(entry.To.OwnerId);
                }
                else
                {
                    failures.Add((entered ? WmsErrorCodes.SerialAlreadyInStock : WmsErrorCodes.SerialNotAtLocation, unit.Serial));
                }
            }
        }

        if (failures.Count > 0)
        {
            var code = failures[0].Code;
            var message = code == WmsErrorCodes.SerialAlreadyInStock
                ? "Esa serie ya está en el inventario: revisa el número."
                : "Esa serie no está donde dice el movimiento: revisa de dónde la sacas.";
            throw new SerialException(code, message, [.. failures.Where(failure => failure.Code == code).Select(failure => failure.Serial)]);
        }
    }

    // §5.4: las entradas sin series de una variante por serie salen de una placa. Las de un mismo origen tienen que sumar exactamente las series
    // que la placa tiene en esa clave (fuera de las que el lote nombra); se les asignan en orden de id. Lo suelto nunca se expande.
    private static void ExpandWholePlacas(
        LedgerBatch batch,
        Dictionary<Guid, SerialUnit> units,
        IReadOnlyList<SerialUnit>[] byEntry,
        Dictionary<Guid, LedgerVariantRules> variants)
    {
        var named = batch.Entries.SelectMany(entry => entry.SerialUnitIds).ToHashSet();
        var groups = batch.Entries
            .Select((entry, index) => (entry, index))
            .Where(item => item.entry.SerialUnitIds.Count == 0 && variants[item.entry.From.VariantId].Tracking == TrackingPolicy.Serial)
            .GroupBy(item => item.entry.From);
        foreach (var group in groups)
        {
            var key = group.Key;
            var inKey = units.Values
                .Where(unit => !named.Contains(unit.Id) && unit.VariantId == key.VariantId && IsAt(unit, key))
                .OrderBy(unit => unit.Id)
                .ToArray();
            if (group.Sum(item => item.entry.Quantity) != inKey.Length)
            {
                throw new WmsDomainException(
                    WmsErrorCodes.SerialRequired, "Este producto se controla por serie: escanea las series que sacas de la placa.");
            }

            var next = 0;
            foreach (var (entry, index) in group)
            {
                var count = (int)entry.Quantity;
                byEntry[index] = inKey[next..(next + count)];
                next += count;
            }
        }

        for (var index = 0; index < byEntry.Length; index++)
        {
            byEntry[index] ??= [];
        }
    }

    private static bool IsAt(SerialUnit unit, StockKey key) =>
        unit.OwnerId == key.OwnerId
        && unit.CurrentLocationId == key.LocationId
        && unit.Status == key.Status
        && unit.HandlingUnitId == key.HandlingUnitId;

    private async Task ApplyDeltaAsync(
        Guid tenantId,
        StockKey key,
        decimal delta,
        decimal reservedDelta,
        LedgerLocationInfo location,
        IReadOnlyDictionary<Guid, Lot> lotsById,
        bool isSaleDebit,
        CancellationToken ct)
    {
        try
        {
            if (reservedDelta != 0m)
            {
                await ReserveAsync(tenantId, key, delta, reservedDelta, location, lotsById, ct);
            }
            else if (delta < 0 && !location.AllowsNegative && isSaleDebit && !location.IsVirtual)
            {
                await SaleDebitAsync(tenantId, key, delta, location, ct);
            }
            else if (delta < 0 && !location.AllowsNegative)
            {
                await DebitAsync(tenantId, key, delta, location, lotsById, ct);
            }
            else
            {
                await UpsertAsync(tenantId, key, delta, location, ct);
            }
        }
        catch (PostgresException exception) when (CheckViolation.Is(
            exception, WmsDbContext.StockBalanceNonNegativeCheck, WmsDbContext.StockBalanceReservedCheck))
        {
            throw TranslateCheck(exception);
        }
    }

    // El UPDATE toma el mismo bloqueo de fila que el upsert y evita chocar con el CHECK: el CHECK aborta la transacción y después ya no
    // se podría leer lo disponible que la pantalla necesita.
    private async Task DebitAsync(
        Guid tenantId,
        StockKey key,
        decimal delta,
        LedgerLocationInfo location,
        IReadOnlyDictionary<Guid, Lot> lotsById,
        CancellationToken ct)
    {
        var status = key.Status.ToString();
        var updated = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            UPDATE wms.stock_balances
            SET on_hand = on_hand + {delta}, version = version + 1, updated_at = now()
            WHERE tenant_id = {tenantId} AND owner_id = {key.OwnerId} AND location_id = {key.LocationId} AND variant_id = {key.VariantId}
              AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid AND handling_unit_id IS NOT DISTINCT FROM {key.HandlingUnitId}::uuid
              AND status = {status}
              AND on_hand + {delta} >= reserved
            RETURNING on_hand AS "OnHand", reserved AS "Reserved"
            """)
            .ToListAsync(ct);
        if (updated.Count > 0)
        {
            return;
        }

        var current = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            SELECT on_hand AS "OnHand", reserved AS "Reserved"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND owner_id = {key.OwnerId} AND location_id = {key.LocationId} AND variant_id = {key.VariantId}
              AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid AND handling_unit_id IS NOT DISTINCT FROM {key.HandlingUnitId}::uuid
              AND status = {status}
            """)
            .ToListAsync(ct);
        var (onHand, reserved) = current.Count > 0 ? (current[0].OnHand, current[0].Reserved) : (0m, 0m);

        if (onHand + delta < 0)
        {
            var lotCode = key.LotId is { } lotId ? lotsById[lotId].Code : null;
            throw new StockInsufficientException(location.Code, key.VariantId, lotCode, onHand - reserved);
        }

        throw new WmsDomainException(WmsErrorCodes.StockReserved, ReservedStockMessage);
    }

    // La salida por venta (§5.5): puede bajar on_hand de cero, pero nunca por debajo de lo asignado (reserved) cuando hay algo asignado.
    // La fila que queda negativa pasa a allows_negative = true y lo conserva, para que CK_stock_balances_on_hand_non_negative no la
    // rechace; como esa marca también relaja CK_stock_balances_reserved, la garantía de lo asignado vive en el WHERE de abajo. Un solo
    // upsert: toma el mismo bloqueo de fila que DebitAsync y, sin fila, la crea ya marcada. Sin filas devueltas, el WHERE lo frenó la
    // asignación.
    private async Task SaleDebitAsync(Guid tenantId, StockKey key, decimal delta, LedgerLocationInfo location, CancellationToken ct)
    {
        var applied = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            INSERT INTO wms.stock_balances
                (tenant_id, owner_id, warehouse_id, location_id, variant_id, lot_id, handling_unit_id, status, on_hand, reserved, allows_negative,
                 version, updated_at)
            VALUES
                ({tenantId}, {key.OwnerId}, {location.WarehouseId}, {key.LocationId}, {key.VariantId}, {key.LotId}::uuid,
                 {key.HandlingUnitId}::uuid, {key.Status.ToString()}, {delta}, 0, true, 1, now())
            ON CONFLICT (tenant_id, owner_id, location_id, variant_id, lot_id, handling_unit_id, status)
            DO UPDATE SET on_hand = wms.stock_balances.on_hand + EXCLUDED.on_hand,
                          allows_negative = wms.stock_balances.allows_negative OR wms.stock_balances.on_hand + EXCLUDED.on_hand < 0,
                          version = wms.stock_balances.version + 1,
                          updated_at = now()
            WHERE wms.stock_balances.reserved = 0 OR wms.stock_balances.on_hand + EXCLUDED.on_hand >= wms.stock_balances.reserved
            RETURNING on_hand AS "OnHand", reserved AS "Reserved"
            """)
            // Sin FirstOrDefaultAsync: componer sobre el SQL lo envolvería en un SELECT, y Postgres lo rechaza para un INSERT ... RETURNING.
            .ToListAsync(ct);
        if (applied.Count == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.StockReserved, ReservedStockMessage);
        }
    }

    // D-11: un cambio de lo apartado (con o sin movimiento de on_hand en la misma clave). El freno es
    // `on_hand + delta >= reserved + reservedDelta` y `reserved + reservedDelta >= 0`: sin reserva (reservedDelta = 0) es el de DebitAsync;
    // con una asignación que viaja, el origen baja los dos y el destino los sube, y nunca queda on_hand < reserved. Una fila nueva sólo
    // vale si ya cumple los CHECK (delta >= reservedDelta > 0, el destino de un viaje); cualquier otra va por un UPDATE, y si no encuentra
    // fila o el WHERE la frena se diagnostica leyendo el saldo (el CHECK abortaría la transacción antes de poder leerlo).
    private async Task ReserveAsync(
        Guid tenantId,
        StockKey key,
        decimal delta,
        decimal reservedDelta,
        LedgerLocationInfo location,
        IReadOnlyDictionary<Guid, Lot> lotsById,
        CancellationToken ct)
    {
        var status = key.Status.ToString();
        var canCreate = reservedDelta > 0 && delta >= reservedDelta;
        var applied = canCreate
            ? await dbContext.Database.SqlQuery<BalanceRow>(
                $"""
                INSERT INTO wms.stock_balances
                    (tenant_id, owner_id, warehouse_id, location_id, variant_id, lot_id, handling_unit_id, status, on_hand, reserved,
                     allows_negative, version, updated_at)
                VALUES
                    ({tenantId}, {key.OwnerId}, {location.WarehouseId}, {key.LocationId}, {key.VariantId}, {key.LotId}::uuid,
                     {key.HandlingUnitId}::uuid, {status}, {delta}, {reservedDelta}, {location.AllowsNegative}, 1, now())
                ON CONFLICT (tenant_id, owner_id, location_id, variant_id, lot_id, handling_unit_id, status)
                DO UPDATE SET on_hand = wms.stock_balances.on_hand + EXCLUDED.on_hand,
                              reserved = wms.stock_balances.reserved + EXCLUDED.reserved,
                              version = wms.stock_balances.version + 1,
                              updated_at = now()
                WHERE wms.stock_balances.on_hand + EXCLUDED.on_hand >= wms.stock_balances.reserved + EXCLUDED.reserved
                  AND wms.stock_balances.reserved + EXCLUDED.reserved >= 0
                RETURNING on_hand AS "OnHand", reserved AS "Reserved"
                """)
                // Sin FirstOrDefaultAsync: componer sobre el SQL lo envolvería en un SELECT, y Postgres lo rechaza para un INSERT ... RETURNING.
                .ToListAsync(ct)
            : await dbContext.Database.SqlQuery<BalanceRow>(
                $"""
                UPDATE wms.stock_balances
                SET on_hand = on_hand + {delta}, reserved = reserved + {reservedDelta}, version = version + 1, updated_at = now()
                WHERE tenant_id = {tenantId} AND owner_id = {key.OwnerId} AND location_id = {key.LocationId} AND variant_id = {key.VariantId}
                  AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid AND handling_unit_id IS NOT DISTINCT FROM {key.HandlingUnitId}::uuid
                  AND status = {status}
                  AND on_hand + {delta} >= reserved + {reservedDelta} AND reserved + {reservedDelta} >= 0
                RETURNING on_hand AS "OnHand", reserved AS "Reserved"
                """)
                .ToListAsync(ct);
        if (applied.Count > 0)
        {
            return;
        }

        var current = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            SELECT on_hand AS "OnHand", reserved AS "Reserved"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND owner_id = {key.OwnerId} AND location_id = {key.LocationId} AND variant_id = {key.VariantId}
              AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid AND handling_unit_id IS NOT DISTINCT FROM {key.HandlingUnitId}::uuid
              AND status = {status}
            """)
            .ToListAsync(ct);
        var (onHand, reserved) = current.Count > 0 ? (current[0].OnHand, current[0].Reserved) : (0m, 0m);

        if (reserved + reservedDelta < 0)
        {
            // Soltar más de lo apartado no lo causa ningún dato de usuario: el llamador y el saldo se descuadraron.
            throw new InvalidOperationException(
                $"The reserved quantity of balance '{key.LocationId}/{key.VariantId}' ({reserved}) cannot take a shift of {reservedDelta}.");
        }

        if (onHand + delta < 0 || reservedDelta > 0)
        {
            // Apartar más de lo disponible, o sacar lo que no hay: no alcanza el saldo.
            var lotCode = key.LotId is { } lotId && lotsById.TryGetValue(lotId, out var lot) ? lot.Code : null;
            throw new StockInsufficientException(location.Code, key.VariantId, lotCode, Math.Max(0m, onHand - reserved));
        }

        throw new WmsDomainException(WmsErrorCodes.StockReserved, ReservedStockMessage);
    }

    private async Task<Dictionary<Guid, Reservation>> LoadCarriedReservationsAsync(
        LedgerBatch batch, Dictionary<Guid, LedgerLocationInfo> locations, CancellationToken ct)
    {
        var carrying = batch.Entries.Where(entry => entry.CarriesReservation is not null).ToArray();
        if (carrying.Length == 0)
        {
            return [];
        }

        var ids = carrying.Select(entry => entry.CarriesReservation!.Value).ToArray();
        var found = await dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == batch.TenantId && ids.Contains(reservation.Id))
            .ToDictionaryAsync(reservation => reservation.Id, ct);
        foreach (var entry in carrying)
        {
            if (!found.TryGetValue(entry.CarriesReservation!.Value, out var reservation))
            {
                throw new InvalidOperationException($"Reservation '{entry.CarriesReservation}' does not exist for the tenant.");
            }

            // La validación de fondo (abierta, en el origen, cubre la cantidad) va después de los bloqueos: ver
            // LockAndRevalidateCarriedAsync. Acá sólo se lee, sin bloquear.
        }

        return found;
    }

    // Orden: saldos de todas las claves del lote (StockKeyComparer), luego las filas de reserva que viajan, y sólo entonces se revalida lo
    // que se leyó antes de los bloqueos. Sin esto, dos confirmaciones de la misma asignación pasaban la lectura sin bloqueo y la segunda
    // caía en una InvalidOperationException (500) o, peor, movía de más. Quien pierde la carrera recibe un 409 reintentable.
    private async Task LockAndRevalidateCarriedAsync(
        LedgerBatch batch, Dictionary<Guid, Reservation> carried, Dictionary<Guid, LedgerLocationInfo> locations, CancellationToken ct)
    {
        var tenantId = batch.TenantId;
        var keys = batch.Entries.SelectMany(entry => new[] { entry.From, entry.To })
            .Concat(batch.ReservationShifts.Select(shift => shift.Key))
            .Distinct()
            .Order(StockKeyComparer.Instance);
        foreach (var key in keys)
        {
            var status = key.Status.ToString();
            var lot = key.LotId;
            var unit = key.HandlingUnitId;
            await dbContext.Database.SqlQuery<int>(
                $"""
                SELECT 1 AS "Value"
                FROM wms.stock_balances
                WHERE tenant_id = {tenantId} AND owner_id = {key.OwnerId} AND location_id = {key.LocationId}
                  AND variant_id = {key.VariantId} AND lot_id IS NOT DISTINCT FROM {lot}::uuid AND status = {status}
                  AND handling_unit_id IS NOT DISTINCT FROM {unit}::uuid
                FOR UPDATE
                """).ToListAsync(ct);
        }

        var ids = carried.Keys.Order().ToArray();
        await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM wms.reservations WHERE tenant_id = {tenantId} AND id = ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);

        foreach (var entry in batch.Entries.Where(entry => entry.CarriesReservation is not null))
        {
            var reservation = carried[entry.CarriesReservation!.Value];
            await dbContext.Entry(reservation).ReloadAsync(ct);
            try
            {
                LedgerReservationRules.EnsureCanCarry(entry, reservation);
                if (locations[entry.To.LocationId].WarehouseId != reservation.WarehouseId)
                {
                    throw new InvalidOperationException($"Reservation '{reservation.Id}' cannot travel to another warehouse.");
                }
            }
            catch (InvalidOperationException exception)
            {
                throw new ResourceConflictException(
                    WmsErrorCodes.ReservationChanged, "La asignación cambió mientras se confirmaba: reintenta.", exception);
            }
        }
    }

    // La fila viaja en la misma transacción que sus saldos (el llamador confirma con SaveChangesAsync): un viaje completo conserva el id; uno
    // parcial deja el resto como otra asignación abierta en el origen.
    private Dictionary<Guid, Guid> MoveCarriedReservations(
        LedgerBatch batch, Dictionary<Guid, Reservation> carried, Dictionary<Guid, LedgerLocationInfo> locations)
    {
        var rests = new Dictionary<Guid, Guid>();
        foreach (var entry in batch.Entries.Where(entry => entry.CarriesReservation is not null))
        {
            var reservation = carried[entry.CarriesReservation!.Value];
            if (reservation.Quantity > entry.Quantity)
            {
                var rest = reservation.Split(entry.Quantity);
                dbContext.Set<Reservation>().Add(rest);
                rests[reservation.Id] = rest.Id;
            }

            reservation.TravelTo(locations[entry.To.LocationId].Id, entry.To.HandlingUnitId);
        }

        return rests;
    }

    private async Task UpsertAsync(Guid tenantId, StockKey key, decimal delta, LedgerLocationInfo location, CancellationToken ct) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO wms.stock_balances
                (tenant_id, owner_id, warehouse_id, location_id, variant_id, lot_id, handling_unit_id, status, on_hand, reserved, allows_negative,
                 version, updated_at)
            VALUES
                ({tenantId}, {key.OwnerId}, {location.WarehouseId}, {key.LocationId}, {key.VariantId}, {key.LotId}::uuid,
                 {key.HandlingUnitId}::uuid, {key.Status.ToString()}, {delta}, 0, {location.AllowsNegative}, 1, now())
            ON CONFLICT (tenant_id, owner_id, location_id, variant_id, lot_id, handling_unit_id, status)
            DO UPDATE SET on_hand = wms.stock_balances.on_hand + EXCLUDED.on_hand,
                          version = wms.stock_balances.version + 1,
                          updated_at = now()
            RETURNING on_hand, reserved
            """,
            ct);

    private static StockMovement ToMovement(
        LedgerBatch batch, LedgerEntry entry, decimal quantity, LedgerCapture? captured, Guid? serialUnitId, DateTimeOffset recordedAt) =>
        StockMovement.Record(
            Guid.CreateVersion7(),
            batch.TenantId,
            entry.From,
            entry.To,
            quantity,
            captured?.Uom,
            captured?.Quantity,
            captured?.Factor,
            entry.Reason,
            entry.Document?.Type,
            entry.Document?.Id,
            entry.Document?.LineId,
            batch.BatchId,
            batch.IdempotencyKey,
            batch.Actor.Id,
            batch.Actor.Type,
            batch.Actor.DeviceId,
            entry.OccurredAt,
            recordedAt,
            entry.ReversesMovementId,
            entry.ReversesOccurredAt,
            entry.OverrideReason,
            serialUnitId);

    private static WmsDomainException TranslateCheck(PostgresException exception) =>
        CheckViolation.Is(exception, WmsDbContext.StockBalanceNonNegativeCheck)
            ? new WmsDomainException(WmsErrorCodes.StockInsufficient, NotEnoughStockMessage, exception)
            : new WmsDomainException(WmsErrorCodes.StockReserved, ReservedStockMessage, exception);

    // Fuera de la clase no existe: es la forma de una fila para SqlQuery, por eso internal y no private (EF la instancia).
    internal sealed record BalanceRow(decimal OnHand, decimal Reserved);

    internal sealed record UnitLocationRow(Guid HandlingUnitId, Guid LocationId);

    /// <summary>Las series de cada entrada, en el orden de <c>LedgerBatch.Entries</c>: las nombradas, o las de la placa que viaja entera.</summary>
    private sealed record SerialResolution(IReadOnlyList<SerialUnit>[] ByEntry)
    {
        public static SerialResolution None(int entries) =>
            new([.. Enumerable.Range(0, entries).Select(_ => (IReadOnlyList<SerialUnit>)[])]);
    }
}
