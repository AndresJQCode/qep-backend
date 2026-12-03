using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Una extensión del turno como la ve el supervisor (decisión 4: quién, cuándo y cuánto; quién es el operario del turno).</summary>
public sealed record OperatorShiftExtensionDto(DateTimeOffset OccurredAt, int Minutes, DateTimeOffset PreviousEndsAt, DateTimeOffset NewEndsAt);

/// <summary>
/// Spec 2026-12-01 §7.5 (S3): un turno del día. <see cref="Name"/> es el nombre de la persona (nulo si el directorio ya no lo tiene: la lista
/// incluye a quien perdió la membresía) y <see cref="ShiftName"/> el del turno del horario (nulo fuera de horario). <see cref="ScheduledEndsAt"/>
/// es el fin al abrir y <see cref="EndsAt"/> el vigente: la diferencia son las <see cref="Extensions"/>, que viajan completas y en orden para que
/// la pantalla no tenga que pedirlas aparte. <see cref="EndReason"/> va por nombre (<c>Operator</c>, <c>ShiftEnd</c>, <c>MaxDuration</c>), nulo
/// con el turno abierto.
/// </summary>
public sealed record OperatorShiftOfDayDto(
    Guid Id,
    Guid MemberId,
    string? Name,
    string? ShiftName,
    bool OutOfSchedule,
    DateTimeOffset StartedAt,
    DateTimeOffset ScheduledEndsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset? EndedAt,
    string? EndReason,
    IReadOnlyList<OperatorShiftExtensionDto> Extensions);

/// <summary>Spec §7.5: los turnos que pertenecen a <see cref="Day"/>, con la zona con la que se cortó el día (la pantalla la muestra y no
/// necesita conocer la del tenant).</summary>
public sealed record OperatorShiftsOfDayDto(Guid WarehouseId, DateOnly Day, string TimeZone, IReadOnlyList<OperatorShiftOfDayDto> Items);

/// <summary><c>day</c> llega como texto para que un valor malo sea un 422 con su campo y no un error de enlace.</summary>
public sealed record ListOperatorShiftsQuery(Guid TenantId, Guid WarehouseId, string? Day) : IQuery<OperatorShiftsOfDayDto>
{
    internal const string DayFormat = "yyyy-MM-dd";

    internal static bool TryParseDay(string? text, out DateOnly day) =>
        DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}

/// <summary>Spec §7.5: <c>errors["day"]</c> si <c>day</c> viene y no es una fecha <c>yyyy-MM-dd</c>.</summary>
public sealed class ListOperatorShiftsValidator : AbstractValidator<ListOperatorShiftsQuery>
{
    public ListOperatorShiftsValidator()
    {
        RuleFor(query => query.Day)
            .Must(day => string.IsNullOrWhiteSpace(day) || ListOperatorShiftsQuery.TryParseDay(day.Trim(), out _))
            .OverridePropertyName("day")
            .WithMessage("El día debe ser una fecha con el formato yyyy-MM-dd.");
    }
}

/// <summary>
/// <c>GET /warehouses/{warehouseId}/operator-shifts?day=</c> (spec 2026-12-01 §7.5, D-6): lectura del supervisor con <c>wms.task.manage</c>;
/// una bodega ajena o inexistente es 403. Los turnos que <b>pertenecen</b> al día (<c>business_day</c>, decisión 3: la Noche que empieza el
/// martes es del martes aunque termine el miércoles) de la bodega donde se iniciaron, por inicio, con sus extensiones. Sin <c>day</c>, el hoy de
/// la zona efectiva de la bodega (la del horario o la del tenant). No entra la productividad (tarjeta «Mi día»).
/// </summary>
public sealed class ListOperatorShiftsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsMemberDirectory members,
    IOperatorShiftRepository shifts,
    IWarehouseShiftScheduleRepository schedules,
    ITenantClock tenantClock,
    IClock clock,
    IValidator<ListOperatorShiftsQuery> validator)
    : IQueryHandler<ListOperatorShiftsQuery, OperatorShiftsOfDayDto>
{
    public async Task<OperatorShiftsOfDayDto> HandleAsync(ListOperatorShiftsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.TaskManage, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        var day = ListOperatorShiftsQuery.TryParseDay(query.Day?.Trim(), out var asked)
            ? asked
            : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, zone).DateTime);

        var rows = await shifts.ListOfDayAsync(query.TenantId, query.WarehouseId, day, cancellationToken);
        var memberIds = rows.Select(row => row.MemberId).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = memberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(query.TenantId, memberIds, cancellationToken);
        var extensions = await shifts.ListExtensionsAsync(query.TenantId, [.. rows.Select(row => row.Id)], cancellationToken);

        var items = rows
            .Select(row => new OperatorShiftOfDayDto(
                row.Id,
                row.MemberId,
                names.GetValueOrDefault(row.MemberId),
                row.ShiftName,
                row.OutOfSchedule,
                row.StartedAt,
                row.ScheduledEndsAt,
                row.EndsAt,
                row.EndedAt,
                row.EndReason?.ToString(),
                extensions.TryGetValue(row.Id, out var made)
                    ? [.. made.Select(extension => new OperatorShiftExtensionDto(
                        extension.OccurredAt, extension.Minutes, extension.PreviousEndsAt, extension.NewEndsAt))]
                    : []))
            .ToList();

        return new OperatorShiftsOfDayDto(query.WarehouseId, day, zone.Id, items);
    }
}
