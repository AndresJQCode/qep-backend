using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Shifts;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Un turno del horario como lo dibuja la consola. Horas locales <c>"HH:mm"</c>; días por nombre de <see cref="DayOfWeek"/>, de lunes a
/// domingo. <see cref="CrossesMidnight"/> va calculado para que la pantalla no repita la regla (<c>endsAt &lt; startsAt</c>).</summary>
public sealed record WarehouseShiftDto(Guid Id, string Name, string StartsAt, string EndsAt, bool CrossesMidnight, IReadOnlyList<string> Days);

/// <summary>
/// Spec 2026-12-01 §7.1: el horario de una bodega. <see cref="TimeZone"/> es la guardada (nula = la del tenant) y <see cref="EffectiveTimeZone"/>
/// la que rige: va calculada porque la consola no conoce la zona del tenant y tendría que pedirla aparte. <see cref="Shifts"/> viene entera y en
/// el orden en que se guardó (regla BFF: una colección que se edita vuelve entera). Sin fila: sin zona, sin turnos y <c>version = 0</c>.
/// </summary>
public sealed record WarehouseShiftScheduleDto(
    Guid WarehouseId, string? TimeZone, string EffectiveTimeZone, IReadOnlyList<WarehouseShiftDto> Shifts, long Version)
{
    public static WarehouseShiftScheduleDto Of(Guid warehouseId, WarehouseShiftSchedule? schedule, string effectiveTimeZone) =>
        schedule is null
            ? new(warehouseId, null, effectiveTimeZone, [], 0)
            : new(
                warehouseId,
                schedule.TimeZone,
                effectiveTimeZone,
                [.. schedule.Shifts.Select(shift => new WarehouseShiftDto(
                    shift.Id,
                    shift.Name,
                    ShiftClock.Format(shift.StartsAt),
                    ShiftClock.Format(shift.EndsAt),
                    shift.CrossesMidnight,
                    [.. shift.DaysOfWeek.Select(day => day.ToString())]))],
                schedule.Version);
}

/// <summary>Las horas del contrato: <c>"HH:mm"</c>, sin segundos.</summary>
internal static class ShiftClock
{
    public const string Format24 = "HH:mm";

    public static string Format(TimeOnly time) => time.ToString(Format24, CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, Format24, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static string DayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "lunes",
        DayOfWeek.Tuesday => "martes",
        DayOfWeek.Wednesday => "miércoles",
        DayOfWeek.Thursday => "jueves",
        DayOfWeek.Friday => "viernes",
        DayOfWeek.Saturday => "sábado",
        _ => "domingo",
    };
}

/// <summary>La zona que rige un horario: la suya o, si no tiene, la del tenant (<c>Tenant.TimeZone</c>, IANA ya validado).</summary>
internal static class ShiftZones
{
    public static async Task<TimeZoneInfo> EffectiveAsync(
        ITenantClock tenantClock, Guid tenantId, WarehouseShiftSchedule? schedule, CancellationToken cancellationToken) =>
        schedule?.TimeZone is { } own
            ? TimeZoneInfo.FindSystemTimeZoneById(own)
            : (await tenantClock.GetAsync(tenantId, cancellationToken)).TimeZone;
}

public sealed record GetWarehouseShiftsQuery(Guid TenantId, Guid WarehouseId) : IQuery<WarehouseShiftScheduleDto>;

/// <summary><c>GET /warehouses/{warehouseId}/shifts</c> (spec §7.1, D-6): <c>wms.task.manage</c>; una bodega ajena o inexistente es 403.</summary>
public sealed class GetWarehouseShiftsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseShiftScheduleRepository schedules,
    ITenantClock tenantClock)
    : IQueryHandler<GetWarehouseShiftsQuery, WarehouseShiftScheduleDto>
{
    public async Task<WarehouseShiftScheduleDto> HandleAsync(GetWarehouseShiftsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.TaskManage, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        return WarehouseShiftScheduleDto.Of(query.WarehouseId, schedule, zone.Id);
    }
}

/// <summary>Un turno en el cuerpo del <c>PUT</c>: sin <see cref="Id"/> es nuevo. Todo llega como texto para que un valor malo sea un 422 con su
/// campo y no un error de enlace.</summary>
public sealed record WarehouseShiftRequest(Guid? Id, string? Name, string? StartsAt, string? EndsAt, IReadOnlyList<string>? Days);

/// <summary>Body of <c>PUT …/warehouses/{warehouseId}/shifts</c>: the whole schedule. A missing <c>version</c> is <c>0</c> (creates it).</summary>
public sealed record ReplaceWarehouseShiftsRequest(string? TimeZone, IReadOnlyList<WarehouseShiftRequest?>? Shifts, long Version);

public sealed record ReplaceWarehouseShiftsCommand(
    Guid TenantId, Guid WarehouseId, string? TimeZone, IReadOnlyList<WarehouseShiftRequest?> Shifts, long Version)
    : ICommand<WarehouseShiftScheduleDto>
{
    public static ReplaceWarehouseShiftsCommand From(Guid tenantId, Guid warehouseId, ReplaceWarehouseShiftsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, warehouseId, request.TimeZone, request.Shifts ?? [], request.Version);
    }
}

/// <summary>
/// Spec §7.1: claves de <c>errors</c> <c>timeZone</c> (no IANA), <c>shifts</c> (más de 10), <c>shifts[i].id</c> (repetido; el «no es de esta
/// bodega» lo dice el handler, que es quien la lee), <c>shifts[i].name</c> (vacío, más de 60, repetido sin distinguir mayúsculas),
/// <c>shifts[i].startsAt</c> / <c>shifts[i].endsAt</c> (no <c>HH:mm</c>, iguales) y <c>shifts[i].days</c> (vacío, desconocido o repetido). El
/// solape (D-2) va en <c>shifts[i].startsAt</c> del turno de mayor posición y nombra al otro y el día; sólo se mira si lo demás es válido.
/// </summary>
public sealed class ReplaceWarehouseShiftsValidator : AbstractValidator<ReplaceWarehouseShiftsCommand>
{
    public ReplaceWarehouseShiftsValidator()
    {
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);

        RuleFor(command => command.TimeZone)
            .Must(zone => ShiftTimeZones.TryNormalize(zone, out _))
            .When(command => command.TimeZone is not null)
            .OverridePropertyName("timeZone")
            .WithMessage("La zona horaria debe ser una zona IANA válida, por ejemplo America/Bogota.");

        RuleFor(command => command.Shifts).Custom((items, context) =>
        {
            if (items.Count > WarehouseShiftSchedule.MaxShifts)
            {
                context.AddFailure("shifts", $"Una bodega tiene como máximo {WarehouseShiftSchedule.MaxShifts} turnos.");
                return;
            }

            var ids = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var slots = new List<ShiftSlot>();
            var allValid = true;
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var prefix = $"shifts[{index}]";
                if (item is null)
                {
                    context.AddFailure($"{prefix}.name", "Cada turno necesita nombre, horas y días.");
                    allValid = false;
                    continue;
                }

                var valid = true;
                if (item.Id is { } id && !ids.Add(id))
                {
                    context.AddFailure($"{prefix}.id", "El turno está repetido.");
                    valid = false;
                }

                var name = item.Name?.Trim() ?? string.Empty;
                if (name.Length is 0 or > WarehouseShift.NameMaxLength)
                {
                    context.AddFailure($"{prefix}.name", $"El nombre va de 1 a {WarehouseShift.NameMaxLength} caracteres.");
                    valid = false;
                }
                else if (!names.Add(WarehouseShiftSchedule.Key(name)))
                {
                    context.AddFailure($"{prefix}.name", "Ya hay un turno con ese nombre en la bodega.");
                    valid = false;
                }

                var hasStart = ShiftClock.TryParse(item.StartsAt, out var startsAt);
                var hasEnd = ShiftClock.TryParse(item.EndsAt, out var endsAt);
                if (!hasStart)
                {
                    context.AddFailure($"{prefix}.startsAt", "La hora de inicio va en formato HH:mm.");
                    valid = false;
                }

                if (!hasEnd)
                {
                    context.AddFailure($"{prefix}.endsAt", "La hora de fin va en formato HH:mm.");
                    valid = false;
                }
                else if (hasStart && startsAt == endsAt)
                {
                    context.AddFailure($"{prefix}.endsAt", "El turno no puede empezar y terminar a la misma hora.");
                    valid = false;
                }

                if (!TryParseDays(item.Days, out var days))
                {
                    context.AddFailure(
                        $"{prefix}.days",
                        $"Elige al menos un día, sin repetir, entre: {string.Join(", ", ShiftDays.WeekOrder)}.");
                    valid = false;
                }

                if (valid)
                {
                    slots.Add(new ShiftSlot(name, startsAt, endsAt, ShiftDays.ToMask(days)));
                }

                allValid &= valid;
            }

            if (allValid && ShiftScheduleCalculator.FindOverlap(slots) is { } overlap)
            {
                context.AddFailure(
                    $"shifts[{overlap.Index}].startsAt",
                    $"Se solapa con el turno «{overlap.OtherName}» el {ShiftClock.DayName(overlap.Day)}.");
            }
        });
    }

    internal static bool TryParseDays(IReadOnlyList<string>? values, out List<DayOfWeek> days)
    {
        days = [];
        if (values is null || values.Count == 0)
        {
            return false;
        }

        foreach (var value in values)
        {
            if (value is null
                || !Enum.GetNames<DayOfWeek>().Contains(value, StringComparer.Ordinal)
                || !Enum.TryParse<DayOfWeek>(value, ignoreCase: false, out var day)
                || days.Contains(day))
            {
                return false;
            }

            days.Add(day);
        }

        return true;
    }
}

/// <summary>
/// <c>PUT /warehouses/{warehouseId}/shifts</c> (spec §7.1): reemplaza el horario entero (alta, edición y borrado en una llamada) con
/// <c>wms.task.manage</c>. Los turnos abiertos que usaban un turno borrado o editado no cambian (D-5: su fin se calculó al abrir).
/// <list type="bullet">
/// <item>Serializa por bodega con el candado <c>shift-schedule:{id}</c> en una transacción y compara la <c>version</c> bajo él (vieja, 412;
/// <c>0</c> crea la fila).</item>
/// <item>Si borra o renombra turnos a un nombre que hoy tiene otro, manda primero ese paso (<see cref="WarehouseShiftSchedule.ReleaseNames"/> +
/// <c>FlushAsync</c>): el índice único por <c>lower(name)</c> es de una expresión, EF no lo conoce y no sabría ordenar un intercambio.</item>
/// <item>Repetir lo mismo es 200 sin subir la versión ni auditar. La auditoría atómica (<c>wms.shift_schedule.updated</c>) lleva lo que
/// cambió.</item>
/// </list>
/// </summary>
public sealed class ReplaceWarehouseShiftsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseShiftScheduleRepository schedules,
    ITenantClock tenantClock,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<ReplaceWarehouseShiftsCommand> validator)
    : ICommandHandler<ReplaceWarehouseShiftsCommand, WarehouseShiftScheduleDto>
{
    public async Task<WarehouseShiftScheduleDto> HandleAsync(ReplaceWarehouseShiftsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.TaskManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"shift-schedule:{command.WarehouseId:N}", cancellationToken);

        var schedule = await schedules.FindForUpdateAsync(command.TenantId, command.WarehouseId, cancellationToken);
        WmsVersions.Ensure(schedule?.Version ?? 0, command.Version);

        var known = schedule?.Shifts.Select(shift => shift.Id).ToHashSet() ?? [];
        var foreign = command.Shifts
            .Select((item, index) => (Item: item!, Index: index))
            .Where(pair => pair.Item.Id is { } id && !known.Contains(id))
            .Select(pair => new ValidationFailure($"shifts[{pair.Index}].id", "El turno no es de esta bodega."))
            .ToList();
        if (foreign.Count > 0)
        {
            throw new ValidationException(foreign);
        }

        string? zone = null;
        if (command.TimeZone is not null && !ShiftTimeZones.TryNormalize(command.TimeZone, out zone))
        {
            throw new ArgumentException("The time zone is not valid.", nameof(command));
        }

        var definitions = command.Shifts.Select(item => Define(item!)).ToList();
        var now = clock.UtcNow;
        var created = schedule is null;
        var before = schedule is null ? Describe(null) : Describe(schedule);
        schedule ??= WarehouseShiftSchedule.Create(command.TenantId, command.WarehouseId, now);
        if (!created && schedule.ReleaseNames(definitions))
        {
            await unitOfWork.FlushAsync(cancellationToken);
        }

        if (schedule.Replace(zone, definitions, now))
        {
            if (created)
            {
                schedules.Add(schedule);
            }

            var after = Describe(schedule);
            var changed = new Dictionary<string, string?>();
            if (before.TimeZone != after.TimeZone)
            {
                changed["timeZone"] = after.TimeZone;
            }

            if (before.Shifts != after.Shifts)
            {
                changed["shifts"] = after.Shifts;
            }

            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                ShiftScheduleUpdated,
                Resources.ShiftSchedule,
                command.WarehouseId.ToString(),
                changed,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var effective = await ShiftZones.EffectiveAsync(tenantClock, command.TenantId, schedule, cancellationToken);
        return WarehouseShiftScheduleDto.Of(command.WarehouseId, schedule, effective.Id);
    }

    private static ShiftDefinition Define(WarehouseShiftRequest item)
    {
        // El validador ya rechazó horas o días inválidos; esto mantiene honesto al handler si se llamara sin él.
        if (!ShiftClock.TryParse(item.StartsAt, out var startsAt)
            || !ShiftClock.TryParse(item.EndsAt, out var endsAt)
            || !ReplaceWarehouseShiftsValidator.TryParseDays(item.Days, out var days))
        {
            throw new ArgumentException("The shift hours or days are not valid.", nameof(item));
        }

        return new ShiftDefinition(item.Id, item.Name ?? string.Empty, startsAt, endsAt, days);
    }

    /// <summary>La foto que va a la auditoría: la zona y los turnos en una línea legible (nombre, horas y días).</summary>
    private static (string? TimeZone, string Shifts) Describe(WarehouseShiftSchedule? schedule) =>
        schedule is null
            ? (null, string.Empty)
            : (schedule.TimeZone, string.Join(
                "; ",
                schedule.Shifts.Select(shift =>
                    $"{shift.Name} {ShiftClock.Format(shift.StartsAt)}-{ShiftClock.Format(shift.EndsAt)} {string.Join(',', shift.DaysOfWeek)}")));
}
