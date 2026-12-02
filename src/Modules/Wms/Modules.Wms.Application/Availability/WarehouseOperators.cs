using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>Cuántos operarios hay en un estado visible. <c>counts</c> trae siempre los cuatro, en el orden del tablero, aunque sean cero:
/// si uno faltara la pantalla tendría que conocer el enum para dibujarlo (regla BFF del repo).</summary>
public sealed record OperatorStatusCountDto(string Status, int Count);

/// <summary>La tarea <c>InProgress</c> del operario, con lo que la tarjeta del tablero dibuja.</summary>
public sealed record OperatorTaskRefDto(Guid TaskId, string Number, string Type);

/// <summary>Spec §7.3: la oferta automática pendiente del operario (desde R4, la del motor; <c>null</c> si no tiene). <c>ExpiresAt</c> es hora
/// del servidor: la pantalla dibuja la cuenta regresiva sin conocer el plazo (D-4).</summary>
public sealed record OperatorPendingOfferDto(Guid TaskId, string Number, string Type, DateTimeOffset ExpiresAt);

/// <summary>
/// Spec 2026-12-01 §7.5 (S2): el turno abierto del operario en el tablero. <see cref="ClosesAt"/> va calculado con la tolerancia del tenant
/// (la pantalla no la conoce) y <see cref="OutOfSchedule"/> es la marca de la decisión 5 para el supervisor. <see cref="Name"/> es nulo fuera
/// de horario. <see cref="Extensions"/> (cuántas veces extendió) y <see cref="ExtendedMinutes"/> (cuánto suman) van los dos (S3): la tarjeta
/// dibuja «extendido 2 veces (120 min)» sin pedir la lista del día ni conocer el paso de cada extensión.
/// </summary>
public sealed record WarehouseOperatorShiftDto(
    string? Name,
    DateOnly BusinessDay,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    DateTimeOffset ClosesAt,
    bool OutOfSchedule,
    int Extensions,
    int ExtendedMinutes);

/// <summary>Un operario en el tablero. <see cref="Status"/> es lo que se dibuja y <see cref="State"/> lo guardado (difieren con
/// <c>NoSignal</c>, desde R3). El tiempo en el estado lo calcula la pantalla con <see cref="ChangedAt"/>, que es hora del servidor.
/// <see cref="CurrentTask"/> es su tarea <c>InProgress</c> <b>en cualquier bodega</b>, no sólo en la del tablero: <c>next</c> acepta otra
/// bodega que la del turno, y la pantalla no debe suponer que la tarea es de ésta. <see cref="Shift"/> es su turno abierto (spec 2026-12-01
/// §7.5), nulo si está <c>OffShift</c> o si su turno es de antes de la tarjeta de turnos y no tiene registro.</summary>
public sealed record WarehouseOperatorDto(
    Guid MemberId,
    string Name,
    string Status,
    string State,
    string? PauseReason,
    DateTimeOffset ChangedAt,
    DateTimeOffset? SignalLostAt,
    OperatorTaskRefDto? CurrentTask,
    OperatorPendingOfferDto? PendingOffer,
    WarehouseOperatorShiftDto? Shift = null);

public sealed record WarehouseOperatorsDto(Guid WarehouseId, IReadOnlyList<OperatorStatusCountDto> Counts, IReadOnlyList<WarehouseOperatorDto> Operators);

public sealed record ListWarehouseOperatorsQuery(Guid TenantId, Guid WarehouseId) : IQuery<WarehouseOperatorsDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/operators</c> (spec 2026-11-30 §7.3, D-2 y D-9): el tablero del supervisor, con <c>wms.task.manage</c>.
/// Salen los operarios cuya última bodega es esa (también los <c>OffShift</c>), con membresía activa y <c>wms.document.read</c>; una
/// bodega ajena o inexistente es 403. Orden: estado (el del tablero) y nombre. «Hoy» no filtra: eso necesita la zona de la bodega, que
/// trae la tarjeta de turnos.
/// </summary>
public sealed class ListWarehouseOperatorsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsMemberDirectory members,
    IOperatorAvailabilityRepository availability,
    IOperatorShiftRepository shifts,
    IWmsSettingsRepository settings)
    : IQueryHandler<ListWarehouseOperatorsQuery, WarehouseOperatorsDto>
{
    public async Task<WarehouseOperatorsDto> HandleAsync(ListWarehouseOperatorsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.TaskManage, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var rows = await availability.ListOfWarehouseAsync(query.TenantId, query.WarehouseId, cancellationToken);
        HashSet<Guid> readers = rows.Count == 0
            ? []
            : [.. await members.ListWithPermissionAsync(query.TenantId, WmsPermissions.DocumentRead, cancellationToken)];
        var visible = rows.Where(row => readers.Contains(row.MemberId)).ToList();
        var ids = visible.Select(row => row.MemberId).ToList();
        IReadOnlyDictionary<Guid, string> names = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(query.TenantId, ids, cancellationToken);
        var working = await availability.ListTasksInProgressAsync(query.TenantId, ids, cancellationToken);
        var offers = await availability.ListPendingOffersAsync(query.TenantId, ids, cancellationToken);
        var onShift = visible.Where(row => row.State != OperatorAvailabilityState.OffShift).Select(row => row.MemberId).ToList();
        var open = await shifts.ListOpenAsync(query.TenantId, onShift, cancellationToken);
        int grace = open.Count == 0
            ? WmsSettings.DefaultShiftGraceMinutes
            : (await settings.FindAsync(query.TenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        var extensions = await shifts.ListExtensionsAsync(query.TenantId, [.. open.Values.Select(shift => shift.Id)], cancellationToken);

        var operators = visible
            .Select(row => (Row: row, Status: OperatorAvailabilityStatuses.Derive(row.State, row.SignalLostAt)))
            .Select(item => new WarehouseOperatorDto(
                item.Row.MemberId,
                names.GetValueOrDefault(item.Row.MemberId) ?? "Sin nombre",
                item.Status.ToString(),
                item.Row.State.ToString(),
                item.Row.PauseReason?.ToString(),
                item.Row.ChangedAt,
                item.Row.SignalLostAt,
                working.TryGetValue(item.Row.MemberId, out var task) ? new OperatorTaskRefDto(task.TaskId, task.Number, task.Type.ToString()) : null,
                offers.TryGetValue(item.Row.MemberId, out var offer)
                    ? new OperatorPendingOfferDto(offer.TaskId, offer.Number, offer.Type.ToString(), offer.ExpiresAt)
                    : null,
                item.Row.State != OperatorAvailabilityState.OffShift && open.TryGetValue(item.Row.MemberId, out var shift)
                    ? new WarehouseOperatorShiftDto(
                        shift.ShiftName, shift.BusinessDay, shift.StartedAt, shift.EndsAt, shift.ClosesAt(grace), shift.OutOfSchedule,
                        extensions.TryGetValue(shift.Id, out var made) ? made.Count : 0, shift.ExtendedMinutes)
                    : null))
            .OrderBy(item => Enum.Parse<OperatorAvailabilityStatus>(item.Status))
            .ThenBy(item => item.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(item => item.MemberId)
            .ToList();

        var counts = OperatorAvailabilityStatuses.BoardOrder
            .Select(status => new OperatorStatusCountDto(status.ToString(), operators.Count(item => item.Status == status.ToString())))
            .ToList();

        return new WarehouseOperatorsDto(query.WarehouseId, counts, operators);
    }
}
