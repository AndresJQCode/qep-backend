using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary><c>period</c> llega como texto para que un valor malo sea un 422 con su campo y no un error de enlace (spec §6.1).</summary>
public sealed record GetMyProductivityQuery(Guid TenantId, Guid WarehouseId, string? Period) : IQuery<MyProductivityDto>
{
    /// <summary>Ausente o en blanco es <see cref="ProductivityPeriod.Today"/>; el validador ya rechazó cualquier otro texto.</summary>
    public ProductivityPeriod ResolvedPeriod => TryParse(Period, out var period) ? period : ProductivityPeriod.Today;

    // Por nombre exacto y sin distinguir mayúsculas: Enum.TryParse aceptaría también "0" o "1".
    internal static bool TryParse(string? text, out ProductivityPeriod period)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value.Equals("today", StringComparison.OrdinalIgnoreCase))
        {
            period = ProductivityPeriod.Today;
            return true;
        }

        period = ProductivityPeriod.Week;
        return value.Equals("week", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Spec §6.3: <c>errors["period"]</c> si <c>period</c> viene y no es <c>today</c> ni <c>week</c>.</summary>
public sealed class GetMyProductivityValidator : AbstractValidator<GetMyProductivityQuery>
{
    public GetMyProductivityValidator()
    {
        RuleFor(query => query.Period)
            .Must(period => GetMyProductivityQuery.TryParse(period, out _))
            .OverridePropertyName("period")
            .WithMessage("El período debe ser today o week.");
    }
}

/// <summary>
/// <c>GET /warehouses/{warehouseId}/me/productivity?period=today|week</c> (spec 2026-12-02 §5.2): «Mi día», la productividad de quien llama en
/// esa bodega. Doble capa de tenant: la política exige <c>wms.document.read</c> y aquí se revalidan tenant, permiso y módulo; una bodega ajena
/// o inexistente es 403, nunca 404; quien no tiene ningún permiso de tipo de tarea o no tiene membresía activa, 403. No filtra por los
/// permisos de tipo actuales: lo que la persona terminó es suyo aunque hoy ya no tenga el permiso de ese tipo. Sólo lectura, sin candados.
/// </summary>
public sealed class GetMyProductivityHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    IWarehouseShiftScheduleRepository schedules,
    IOperatorShiftRepository shifts,
    IWmsSettingsRepository settings,
    IProductivityReadQueries reads,
    ITenantClock tenantClock,
    IClock clock,
    IValidator<GetMyProductivityQuery> validator)
    : IQueryHandler<GetMyProductivityQuery, MyProductivityDto>
{
    public async Task<MyProductivityDto> HandleAsync(GetMyProductivityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        if (TaskTypePermissions.AllowedFor(executionContext).Count == 0)
        {
            throw WmsAuthorization.Denied();
        }

        var member = await caller.RequireAsync(query.TenantId, cancellationToken);

        // D-8: la zona efectiva de la bodega, la misma con la que se calculó el business_day de los turnos.
        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        var now = clock.UtcNow;
        var latest = await shifts.FindLatestAsync(query.TenantId, member, cancellationToken);
        var period = query.ResolvedPeriod;
        var (from, to) = ProductivityPeriods.Resolve(
            period, latest is null ? null : new ProductivityShift(latest.MemberId, latest.BusinessDay, latest.StartedAt, latest.EndedAt), now, zone);

        // §5.3: el límite de abajo es exacto (un turno que empieza antes de from es de un día anterior); el de arriba cubre los turnos de `to`
        // que terminan al día siguiente. Un turno de `to` extendido más de 24 h pierde lo terminado después: límite aceptado en el spec.
        var calendar = new TenantCalendar(now, zone);
        // Tarjeta YH7rd6K2: la lectura empieza `2 × grace` antes de `from` (el turno abre hasta `grace` antes de su hora y el cierre cuenta hasta `grace` antes de abrir) porque una tarea cerrada en la ventana de inicio anticipado del primer
        // turno es de ese turno (mismo cálculo que el equipo del supervisor).
        var grace = (await settings.FindAsync(query.TenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        var tasks = await reads.ListCompletedTasksAsync(
            query.TenantId,
            query.WarehouseId,
            calendar.StartOfDayUtc(from).AddMinutes(-2 * grace),
            calendar.EndOfDayExclusiveUtc(to).AddDays(1),
            null,
            cancellationToken);

        var signers = tasks
            .SelectMany(task => task.Events)
            .Where(value => value.Kind == TaskEventKind.Completed && value.MemberId is not null)
            .Select(value => value.MemberId!.Value)
            .Distinct()
            .ToList();
        IReadOnlyList<ProductivityShift> shiftsOfSigners = [];
        IReadOnlyList<ProductivityAvailabilityChange> availability = [];
        if (signers.Count > 0)
        {
            // El turno de from − 1 hace falta para excluir lo que le pertenece (la Noche de ayer que terminó hoy), y el de to + 1 para excluir
            // lo cerrado en su ventana de inicio anticipado (el turno de las 00:00 de mañana).
            shiftsOfSigners = await reads.ListShiftsAsync(query.TenantId, signers, from.AddDays(-1), to.AddDays(1), cancellationToken);

            // §5.3: del primer inicio de tramo al último fin; el estado al empezar lo trae la lectura (último cambio anterior).
            if (ProductivityCalculator.AvailabilityWindow(tasks) is var (since, until))
            {
                availability = await reads.ListAvailabilityChangesAsync(query.TenantId, signers, since, until, cancellationToken);
            }
        }

        var computed = ProductivityCalculator.Compute(member, from, to, zone, now, tasks, shiftsOfSigners, availability, grace);
        return new MyProductivityDto(
            period.ToString(), from, to, zone.Id, computed.Mine, computed.WarehouseAverage, computed.Completed, computed.CompletedTruncated);
    }
}

/// <summary>
/// Spec 2026-12-02 §6.2 («Mi día»), respuesta de <c>GET /warehouses/{warehouseId}/me/productivity</c>. Motivos (BFF, la pantalla Android):
/// <see cref="Period"/> devuelve por nombre (<c>Today</c>/<c>Week</c>) lo que se calculó, también cuando no vino <c>period</c>.
/// <see cref="From"/>, <see cref="To"/> y <see cref="TimeZone"/> van porque el subtítulo muestra el día del negocio, que con un turno de noche
/// no es la fecha del celular, y la zona sirve para mostrar «terminó 10:32» con la hora de la bodega; en <c>Today</c>, <c>From = To</c>.
/// <see cref="WarehouseAverage"/> es <c>null</c>, y no ceros, si no hay al menos 3 personas con tareas <b>además</b> de quien consulta (4 con
/// ella), y sus tres cifras van en múltiplos de 5: con pocas personas, o con cifras exactas comparadas antes y después de que alguien cierre
/// una tarea, restando las suyas se acercaría a las cifras de otra (Ley 1581, D-6, decisión del owner 2026-12-02); por eso tampoco viaja el
/// tamaño de la población. <see cref="Mine"/> no se redondea a 5. <see cref="CompletedTruncated"/> explica por qué la lista puede ser más
/// corta que <c>Mine.TasksCompleted</c> (tope de 100, la más reciente primero).
/// </summary>
public sealed record MyProductivityDto(
    string Period,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    ProductivityFiguresDto Mine,
    ProductivityFiguresDto? WarehouseAverage,
    IReadOnlyList<ProductivityTaskDto> Completed,
    bool CompletedTruncated);

/// <summary>
/// Las tres cifras, ya redondeadas a entero con <c>MidpointRounding.AwayFromZero</c> (D-7): la pantalla dibuja enteros («42», «11 min») y el
/// celular no calcula. En el promedio de la bodega, al múltiplo de 5 más cercano (D-6). <see cref="LinesPerHour"/> es líneas entre horas trabajadas (0 sin tiempo) y <see cref="AvgTaskMinutes"/> minutos
/// trabajados entre tareas (0 sin tareas). En el promedio de la bodega las tasas son agregadas (no el promedio de los promedios) y
/// <see cref="TasksCompleted"/> es tareas por persona.
/// </summary>
public sealed record ProductivityFiguresDto(int TasksCompleted, int LinesPerHour, int AvgTaskMinutes);

/// <summary>
/// Una tarea terminada de la lista. <see cref="Number"/> es el código que la pantalla muestra (el mismo de <c>TaskSummaryDto.Number</c>);
/// <see cref="Type"/> va por nombre (<c>Putaway</c>), el diccionario lo tiene la app. <see cref="LineCount"/> son las líneas <c>Done</c> o
/// <c>Short</c> («8 líneas»), que Android pidió para no leer la tarea. <see cref="CompletedAt"/> es la hora del cierre (para un cierre del
/// operario, la del escaneo). <see cref="DurationSeconds"/> va en segundos para que la app la formatee sin perder precisión («9 min»,
/// «1 h 5 min»): es el tiempo que la persona la tuvo reclamada, sin pausas ni fuera de turno.
/// </summary>
public sealed record ProductivityTaskDto(
    Guid TaskId, string Number, string Type, int LineCount, DateTimeOffset CompletedAt, long DurationSeconds);
