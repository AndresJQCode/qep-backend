using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Application;

/// <summary>El turno del horario que abriría: horas locales <c>"HH:mm"</c>.</summary>
public sealed record CurrentShiftRefDto(Guid Id, string Name, string StartsAt, string EndsAt);

/// <summary>
/// Spec 2026-12-01 §7.3: el turno que abriría quien pulsa «Iniciar turno» ahora en esa bodega, para el aviso «Estás fuera del horario de
/// turnos» de la pantalla de inicio. Con turno: <see cref="Shift"/>, <see cref="EndKind"/> <c>Schedule</c> y <see cref="BusinessDay"/> el día en
/// que la ocurrencia empieza. Fuera de horario: <see cref="OutOfSchedule"/> <c>true</c>, <see cref="Shift"/> nulo y <c>MaxDuration</c>. Sin
/// turnos en la bodega: <see cref="HasSchedule"/> <c>false</c> y <see cref="OutOfSchedule"/> <c>false</c> (no hay horario del que estar fuera).
/// <see cref="EndsAt"/> y <see cref="ClosesAt"/> van calculados en UTC: la app no conoce la tolerancia ni la duración máxima del tenant.
/// </summary>
public sealed record CurrentShiftDto(
    Guid WarehouseId,
    bool HasSchedule,
    bool OutOfSchedule,
    CurrentShiftRefDto? Shift,
    DateOnly BusinessDay,
    DateTimeOffset EndsAt,
    DateTimeOffset ClosesAt,
    string EndKind);

public sealed record GetCurrentShiftQuery(Guid TenantId, Guid WarehouseId) : IQuery<CurrentShiftDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/shifts/current</c> (spec §7.3, D-6): lo pide el operario con <c>wms.document.read</c>; una bodega ajena o
/// inexistente es 403. Es <see cref="ShiftScheduleCalculator.Resolve"/> con la hora del servidor, sin efectos: no abre nada. La respuesta del
/// <c>PUT /me/availability</c> sigue siendo la autoridad (entre esta lectura y el toque pudo empezar o terminar un turno).
/// </summary>
public sealed class GetCurrentShiftHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseShiftScheduleRepository schedules,
    IWmsSettingsRepository settings,
    ITenantClock tenantClock,
    IClock clock)
    : IQueryHandler<GetCurrentShiftQuery, CurrentShiftDto>
{
    public async Task<CurrentShiftDto> HandleAsync(GetCurrentShiftQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        var row = await settings.FindAsync(query.TenantId, cancellationToken);
        int grace = row?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        int max = row?.MaxShiftMinutes ?? WmsSettings.DefaultMaxShiftMinutes;
        var shifts = schedule?.Shifts ?? [];

        var opened = ShiftScheduleCalculator.Resolve(shifts, zone, clock.UtcNow, grace, max);
        return new CurrentShiftDto(
            query.WarehouseId,
            shifts.Count > 0,
            opened.OutOfSchedule,
            opened.ScheduleShiftId is { } id
                ? new CurrentShiftRefDto(id, opened.Name!, ShiftClock.Format(opened.StartsAtLocal!.Value), ShiftClock.Format(opened.EndsAtLocal!.Value))
                : null,
            opened.BusinessDay,
            opened.EndsAt,
            opened.ClosesAt(grace),
            opened.EndKind.ToString());
    }
}
