using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las reservas de demanda sobre <c>wms.reservations</c> (location_id nulo). No escribe saldos: el ledger sigue siendo el único que
/// los toca. Cerrar y consumir guardan antes de volver (<see cref="IWmsUnitOfWork.FlushAsync"/>): el índice único parcial de las
/// abiertas no es diferible, y EF no garantiza que el UPDATE de la vieja vaya antes del INSERT de la nueva.
/// <para><b>Orden de bloqueos.</b> Ninguna operación toca <c>balance_change_queue</c> por su cuenta: sólo anota las claves. Quien
/// llama las pasa a la unidad de trabajo con <see cref="EnqueueChangesAsync"/>, que las encola con las del ledger al guardar: la cola
/// es el último bloqueo de una transacción (<c>InventoryLedger</c>, S26). Encolar antes tomaría la fila de la cola y luego la del
/// saldo, al revés que un asiento concurrente: un deadlock 40P01.</para>
/// </summary>
internal sealed class DemandReservations(
    WmsDbContext dbContext,
    IWmsUnitOfWork unitOfWork,
    IBalanceChangeQueue balanceChanges,
    IClock clock) : IDemandReservations
{
    private readonly HashSet<BalanceChangeKey> _pending = [];

    public Task OpenAsync(DemandLine line, Guid warehouseId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(line);

        dbContext.Set<Reservation>().Add(Reservation.OpenDemand(
            line.TenantId,
            line.OwnerId,
            warehouseId,
            line.VariantId,
            line.Quantity,
            line.DemandType,
            line.DemandId,
            line.DemandLineId,
            clock.UtcNow));
        _pending.Add(new BalanceChangeKey(line.TenantId, line.OwnerId, warehouseId, line.VariantId));
        return Task.CompletedTask;
    }

    public async Task RaiseAsync(DemandLine line, Guid warehouseId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(line);

        var open = await FindOpenLineAsync(line.TenantId, line.DemandType, line.DemandId, line.DemandLineId, ct);
        if (open is not null)
        {
            await CloseAndFlushAsync(open, ct);
            line = line with { Quantity = open.Quantity + line.Quantity };
            warehouseId = open.WarehouseId;
        }

        await OpenAsync(line, warehouseId, ct);
        // RestoreAsync puede venir detrás en la misma transacción (Adjust) y busca la abierta con una consulta: sin enviarla abriría
        // otra y chocaría con IX_reservations_open_demand.
        await unitOfWork.FlushAsync(ct);
    }

    // Anota en la cola de la unidad de trabajo, que la encola junto con la del ledger al guardar: un solo INSERT ordenado y último.
    public Task EnqueueChangesAsync(CancellationToken ct)
    {
        if (_pending.Count > 0)
        {
            balanceChanges.Stage(_pending);
            _pending.Clear();
        }

        return Task.CompletedTask;
    }

    public async Task CloseAllAsync(Guid tenantId, string demandType, Guid demandId, CancellationToken ct)
    {
        var open = await LoadOpenAsync(tenantId, demandType, demandId, ct);
        foreach (var reservation in open)
        {
            reservation.Close();
        }

        await unitOfWork.FlushAsync(ct);
        Track(open);
    }

    public async Task ShrinkAsync(
        Guid tenantId, string demandType, Guid demandId, Guid demandLineId, decimal covered, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(covered, 0m);

        var open = await FindOpenLineAsync(tenantId, demandType, demandId, demandLineId, ct);
        if (open is null)
        {
            return;
        }

        var rest = open.Quantity - covered;
        await CloseAndFlushAsync(open, ct);
        if (rest > 0m)
        {
            dbContext.Set<Reservation>().Add(Reservation.OpenDemand(
                open.TenantId, open.OwnerId, open.WarehouseId, open.VariantId, rest, open.DemandType, open.DemandId, demandLineId, clock.UtcNow));
        }
    }

    public async Task RestoreAsync(
        Guid tenantId, string demandType, Guid demandId, Guid demandLineId, decimal released, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(released, 0m);

        var demand = await dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == demandType
                && reservation.DemandId == demandId
                && reservation.DemandLineId == demandLineId
                && reservation.LocationId == null)
            .OrderByDescending(reservation => reservation.CreatedAt)
            .ThenByDescending(reservation => reservation.Id)
            .ToListAsync(ct);
        if (demand.Count == 0)
        {
            return;
        }

        var template = demand[0];
        var open = demand.Find(reservation => reservation.Status == ReservationStatus.Open);
        var quantity = released + (open?.Quantity ?? 0m);
        if (open is not null)
        {
            await CloseAndFlushAsync(open, ct);
        }

        dbContext.Set<Reservation>().Add(Reservation.OpenDemand(
            template.TenantId, template.OwnerId, template.WarehouseId, template.VariantId, quantity, template.DemandType, template.DemandId,
            demandLineId, clock.UtcNow));
        // T6 §5.8: el faltante de un Pick suelta y re-asigna en la misma transacción, y ShrinkAsync busca la demanda abierta con una consulta:
        // sin enviarla, la re-asignación no la vería y la demanda contaría dos veces lo que se volvió a apartar.
        await unitOfWork.FlushAsync(ct);
        Track([template]);
    }

    public async Task<IReadOnlyList<Reservation>> ConsumeAllAsync(Guid tenantId, string demandType, Guid demandId, CancellationToken ct)
    {
        var open = await LoadOpenAsync(tenantId, demandType, demandId, ct);
        foreach (var reservation in open)
        {
            reservation.Consume();
        }

        await unitOfWork.FlushAsync(ct);
        Track(open);
        return open;
    }

    public async Task ReopenConsumedAsync(
        Guid tenantId, string demandType, Guid demandId, IReadOnlyCollection<Guid> demandLineIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(demandLineIds);
        if (demandLineIds.Count == 0)
        {
            return;
        }

        var lineIds = demandLineIds.ToArray();
        var demand = await dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == demandType
                && reservation.DemandId == demandId
                && lineIds.Contains(reservation.DemandLineId!.Value)
                && reservation.LocationId == null)
            .OrderByDescending(reservation => reservation.CreatedAt)
            .ThenByDescending(reservation => reservation.Id)
            .ToListAsync(ct);

        // La primera de cada línea es la última que tuvo: Released quiere decir que una edición la quitó y no vuelve.
        var consumed = demand
            .GroupBy(reservation => reservation.DemandLineId!.Value)
            .Select(line => line.First())
            .Where(reservation => reservation.Status == ReservationStatus.Consumed)
            .ToList();
        var now = clock.UtcNow;
        foreach (var reservation in consumed)
        {
            dbContext.Set<Reservation>().Add(Reservation.OpenDemand(
                reservation.TenantId,
                reservation.OwnerId,
                reservation.WarehouseId,
                reservation.VariantId,
                reservation.Quantity,
                reservation.DemandType,
                reservation.DemandId,
                reservation.DemandLineId!.Value,
                now));
        }

        Track(consumed);
    }

    // Sólo las de demanda (sin ubicación): una asignación de T5 sobre el mismo pedido no se cierra ni se consume acá.
    private async Task<List<Reservation>> LoadOpenAsync(Guid tenantId, string demandType, Guid demandId, CancellationToken ct) =>
        await dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == demandType
                && reservation.DemandId == demandId
                && reservation.Status == ReservationStatus.Open
                && reservation.LocationId == null)
            .ToListAsync(ct);

    private Task<Reservation?> FindOpenLineAsync(
        Guid tenantId, string demandType, Guid demandId, Guid demandLineId, CancellationToken ct) =>
        dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == demandType
                && reservation.DemandId == demandId
                && reservation.DemandLineId == demandLineId
                && reservation.Status == ReservationStatus.Open
                && reservation.LocationId == null)
            .SingleOrDefaultAsync(ct);

    // El índice único de las abiertas no es diferible: el cierre se envía antes de abrir la que la reemplaza.
    private async Task CloseAndFlushAsync(Reservation open, CancellationToken ct)
    {
        open.Close();
        await unitOfWork.FlushAsync(ct);
        Track([open]);
    }

    private void Track(IEnumerable<Reservation> reservations)
    {
        foreach (var reservation in reservations)
        {
            _pending.Add(new BalanceChangeKey(reservation.TenantId, reservation.OwnerId, reservation.WarehouseId, reservation.VariantId));
        }
    }
}
