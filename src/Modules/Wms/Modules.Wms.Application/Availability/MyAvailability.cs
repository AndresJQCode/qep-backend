using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-11-30 §7.1 (D-7): el último turno, abierto o recién cerrado, para la pantalla «Terminaste tu turno». Spec 2026-12-01 §7.4 (S2)
/// suma, aditivo, el registro del turno: <see cref="Name"/> (nulo fuera de horario), <see cref="BusinessDay"/>, la marca
/// <see cref="OutOfSchedule"/>, cómo se fijó el fin (<see cref="EndKind"/>), <see cref="EndsAt"/>, y <see cref="ClosesAt"/> y
/// <see cref="WarnAt"/> calculados con la tolerancia del tenant: la app programa la alarma del aviso a <c>warnAt</c> sin conocer la tolerancia
/// ni la regla del cierre. <see cref="EndReason"/> dice por qué terminó (nulo con el turno abierto). Con un turno de antes de esta tarjeta, que
/// no tiene registro, los campos nuevos van nulos y <see cref="ExtendedMinutes"/> en 0.
/// </summary>
public sealed record ShiftSummaryDto(
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    int TasksCompleted,
    long WorkedSeconds,
    long PausedSeconds,
    Guid? Id = null,
    string? Name = null,
    DateOnly? BusinessDay = null,
    bool? OutOfSchedule = null,
    string? EndKind = null,
    DateTimeOffset? EndsAt = null,
    DateTimeOffset? ClosesAt = null,
    DateTimeOffset? WarnAt = null,
    int ExtendedMinutes = 0,
    string? EndReason = null);

/// <summary>
/// Spec 2026-11-30 §7.1: el estado del operario como lo dibuja la app. <see cref="State"/> es lo guardado y <see cref="Status"/> lo que se
/// dibuja (<c>NoSignal</c> si aplica): los dos viajan porque la app no conoce el umbral de señal y no puede derivarlo. Los enums van por
/// nombre (D-1) y el diccionario de textos lo tiene la pantalla. <see cref="ChangedAt"/> es hora del servidor: el contador «En pausa
/// desde» la usa, no la del celular. <see cref="Version"/> ordena los <c>wmsAvailabilityChanged</c>: la app relee si llega una mayor.
/// </summary>
public sealed record MyAvailabilityDto(
    string State,
    string Status,
    string? PauseReason,
    Guid? WarehouseId,
    DateTimeOffset? ChangedAt,
    DateTimeOffset? ShiftStartedAt,
    long Version,
    ShiftSummaryDto? Shift)
{
    /// <summary>Sin fila: fuera de turno, versión 0, sin turno.</summary>
    public static MyAvailabilityDto WithoutRow { get; } =
        new(nameof(OperatorAvailabilityState.OffShift), nameof(OperatorAvailabilityStatus.OffShift), null, null, null, null, 0, null);
}

/// <summary>
/// Arma el <see cref="MyAvailabilityDto"/>: el resumen del último turno sale del historial y de las tareas cerradas por el miembro en esa
/// ventana, y el registro del turno (spec 2026-12-01 §7.4) del último <see cref="OperatorShift"/> del miembro, sólo si es el mismo turno que
/// marca la fila (mismo inicio): un turno abierto por un pod viejo durante el despliegue no tiene registro, y mostrar el anterior lo
/// confundiría con el actual.
/// </summary>
public sealed class MyAvailabilityComposer(
    IOperatorAvailabilityRepository availability,
    IOperatorShiftRepository shifts,
    IWmsSettingsRepository settings)
{
    public async Task<MyAvailabilityDto> ComposeAsync(OperatorAvailability? row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (row is null)
        {
            return MyAvailabilityDto.WithoutRow;
        }

        ShiftSummaryDto? shift = null;
        if (row.ShiftStartedAt is { } startedAt)
        {
            DateTimeOffset? endedAt = row.State == OperatorAvailabilityState.OffShift ? row.ChangedAt : null;
            var until = endedAt ?? now;
            var changes = await availability.ListChangesAsync(row.TenantId, row.MemberId, startedAt, until, cancellationToken);
            var completed = await availability.CountCompletedTasksAsync(row.TenantId, row.MemberId, startedAt, until, cancellationToken);
            var summary = ShiftSummary.Compute(startedAt, endedAt, now, changes, completed);
            shift = new ShiftSummaryDto(summary.StartedAt, summary.EndedAt, summary.TasksCompleted, summary.WorkedSeconds, summary.PausedSeconds);

            var record = await shifts.FindLatestAsync(row.TenantId, row.MemberId, cancellationToken);
            if (record is not null && SameInstant(record.StartedAt, startedAt))
            {
                var grace = (await settings.FindAsync(row.TenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
                shift = shift with
                {
                    Id = record.Id,
                    Name = record.ShiftName,
                    BusinessDay = record.BusinessDay,
                    OutOfSchedule = record.OutOfSchedule,
                    EndKind = record.EndKind.ToString(),
                    EndsAt = record.EndsAt,
                    ClosesAt = record.ClosesAt(grace),
                    WarnAt = record.WarnAt(grace),
                    ExtendedMinutes = record.ExtendedMinutes,
                    EndReason = record.EndReason?.ToString(),
                };
            }
        }

        return new MyAvailabilityDto(
            row.State.ToString(),
            OperatorAvailabilityStatuses.Derive(row.State, row.SignalLostAt).ToString(),
            row.PauseReason?.ToString(),
            row.WarehouseId,
            row.ChangedAt,
            row.ShiftStartedAt,
            row.Version,
            shift);
    }

    // La base guarda microsegundos y la memoria ticks de 100 ns: el instante recién escrito y el releído difieren por debajo del milisegundo.
    private static bool SameInstant(DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() < TimeSpan.FromMilliseconds(1);
}

public sealed record GetMyAvailabilityQuery(Guid TenantId) : IQuery<MyAvailabilityDto>;

/// <summary><c>GET /me/availability</c>: política <c>wms.document.read</c>, la de las rutas del operario. Sin membresía activa, 403.</summary>
public sealed class GetMyAvailabilityHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IOperatorAvailabilityRepository availability,
    MyAvailabilityComposer composer,
    IClock clock)
    : IQueryHandler<GetMyAvailabilityQuery, MyAvailabilityDto>
{
    public async Task<MyAvailabilityDto> HandleAsync(GetMyAvailabilityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        var member = await caller.RequireAsync(query.TenantId, cancellationToken);

        var row = await availability.FindAsync(query.TenantId, member, cancellationToken);
        return await composer.ComposeAsync(row, clock.UtcNow, cancellationToken);
    }
}

/// <summary>Cuerpo de <c>PUT /me/availability</c>. Sin <c>version</c> ni <c>Idempotency-Key</c>: el estado es absoluto y gana el último
/// (spec §7.1); dos celulares del mismo operario no necesitan un 412 para esto.</summary>
public sealed record ChangeAvailabilityRequest(string? State, string? PauseReason, Guid? WarehouseId, string? DeviceId);

public sealed record ChangeMyAvailabilityCommand(Guid TenantId, string State, string? PauseReason, Guid? WarehouseId, string DeviceId)
    : ICommand<MyAvailabilityDto>
{
    public static ChangeMyAvailabilityCommand From(Guid tenantId, ChangeAvailabilityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.State ?? string.Empty, request.PauseReason, request.WarehouseId, request.DeviceId ?? string.Empty);
    }
}

/// <summary>Spec §7.1: <c>errors</c> con <c>state</c> (nombre desconocido), <c>pauseReason</c> (falta con <c>Paused</c>, sobra sin él o es
/// desconocido), <c>warehouseId</c> (obligatorio salvo con <c>OffShift</c>) y <c>deviceId</c>. Un motivo vacío cuenta como ausente.</summary>
public sealed class ChangeMyAvailabilityValidator : AbstractValidator<ChangeMyAvailabilityCommand>
{
    public ChangeMyAvailabilityValidator()
    {
        RuleFor(command => command.State)
            .Must(state => OperatorAvailabilityStates.TryParse(state, out _))
            .OverridePropertyName("state")
            .WithMessage("El estado debe ser Available, Paused u OffShift.");

        When(command => IsState(command, OperatorAvailabilityState.Paused), () =>
            RuleFor(command => command.PauseReason)
                .Must(reason => PauseReasons.TryParse(reason, out _))
                .OverridePropertyName("pauseReason")
                .WithMessage("Para pausar elige un motivo: Meal, Meeting, Break, Other o Inactivity."));

        When(command => IsKnownState(command) && !IsState(command, OperatorAvailabilityState.Paused), () =>
            RuleFor(command => command.PauseReason)
                .Must(string.IsNullOrWhiteSpace)
                .OverridePropertyName("pauseReason")
                .WithMessage("El motivo sólo va con el estado Paused."));

        When(command => IsKnownState(command) && !IsState(command, OperatorAvailabilityState.OffShift), () =>
            RuleFor(command => command.WarehouseId)
                .Must(warehouse => warehouse is { } id && id != Guid.Empty)
                .OverridePropertyName("warehouseId")
                .WithMessage("Indica la bodega donde vas a trabajar."));

        RuleFor(command => command.DeviceId)
            .MustBeADeviceId()
            .OverridePropertyName("deviceId");
    }

    private static bool IsKnownState(ChangeMyAvailabilityCommand command) => OperatorAvailabilityStates.TryParse(command.State, out _);

    private static bool IsState(ChangeMyAvailabilityCommand command, OperatorAvailabilityState expected) =>
        OperatorAvailabilityStates.TryParse(command.State, out var state) && state == expected;
}

/// <summary>
/// <c>PUT /me/availability</c> (spec §7.1). Política <c>wms.document.read</c> y, como «Siguiente tarea», al menos un permiso de tipo de
/// tarea (si no, 403). La bodega se comprueba sólo si el estado la usa (con <c>OffShift</c> se ignora): ajena o inexistente es 403, nunca
/// 404. Toma el candado del operario (<c>task-member:{id}</c>, el mismo de las tareas: el motor de R4 lo revalida bajo él) antes de leer la
/// fila, así que dos cambios de la misma persona se serializan y la fila no se crea dos veces. Repetir el mismo estado es 200 sin escribir.
/// Pausar o salir con una tarea en curso no la suelta, pero desde ese momento corre su plazo (spec 2026-12-01 §4.7). Lo en vivo (<c>wmsAvailabilityChanged</c>, <c>wmsOperatorsChanged</c>) lo publica
/// <c>WmsUnitOfWork</c> tras el commit.
/// </summary>
public sealed class ChangeMyAvailabilityHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IOperatorAvailabilityRepository availability,
    IWarehouseTaskRepository tasks,
    OperatorShiftLifecycle shifts,
    OperatorOfferRelease offers,
    MyAvailabilityComposer composer,
    IClock clock,
    IValidator<ChangeMyAvailabilityCommand> validator)
    : ICommandHandler<ChangeMyAvailabilityCommand, MyAvailabilityDto>
{
    public async Task<MyAvailabilityDto> HandleAsync(ChangeMyAvailabilityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        if (TaskTypePermissions.AllowedFor(executionContext).Count == 0)
        {
            throw WmsAuthorization.Denied();
        }

        // El validador ya rechazó lo demás; esto mantiene honesto al handler si se llama sin él.
        if (!OperatorAvailabilityStates.TryParse(command.State, out var state))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "The availability state is not valid.");
        }

        PauseReason? reason = PauseReasons.TryParse(command.PauseReason, out var parsed) ? parsed : null;
        Guid? warehouseId = state == OperatorAvailabilityState.OffShift ? null : command.WarehouseId;
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, command.TenantId, warehouseId, cancellationToken);

        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(member), cancellationToken);

        var row = await availability.LockForUpdateAsync(command.TenantId, member, cancellationToken);
        if (row is null && state == OperatorAvailabilityState.OffShift)
        {
            // Salir sin haber entrado: nada que guardar (y nada que crear).
            return MyAvailabilityDto.WithoutRow;
        }

        var created = row is null;
        row ??= OperatorAvailability.Create(command.TenantId, member, now);
        var wasOffShift = row.State == OperatorAvailabilityState.OffShift;
        var entry = row.Change(state, reason, warehouseId, command.DeviceId, AvailabilitySource.Operator, now);
        if (entry is not null)
        {
            if (created)
            {
                availability.Add(row);
            }

            availability.AddEvent(entry);

            // Spec 2026-12-01 §4.6: iniciar turno lo abre con el horario de la bodega pedida; salir lo cierra como Operator. Pausar, volver
            // de la pausa o cambiar de bodega en turno no lo tocan (no se «renueva» el turno cambiando de bodega).
            if (wasOffShift && state == OperatorAvailabilityState.Available)
            {
                await shifts.OpenAsync(command.TenantId, member, warehouseId!.Value, row.ShiftStartedAt ?? now, cancellationToken);
            }
            else if (state == OperatorAvailabilityState.OffShift)
            {
                await shifts.CloseAsync(command.TenantId, member, ShiftEndReason.Operator, now, cancellationToken);
            }

            await StartTheLeaseAsync(command.TenantId, member, row, now, cancellationToken);
            await offers.ReleaseAsync(command.TenantId, member, row, now, cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(row, now, cancellationToken);
    }

    // Spec 2026-12-01 §4.7: con la app conectada en la pausa, el barrido renovaría el reclamo para siempre. Quien queda Paused u OffShift
    // conserva su tarea en curso (no es un Unclaim: wms.md prohíbe soltarla), pero el plazo cuenta desde el cambio; el barrido no la renueva
    // mientras siga así. Volver a Available no la toca: la renueva el barrido en su siguiente pasada. Orden de wms.md: operario → fila → tarea.
    private async Task StartTheLeaseAsync(
        Guid tenantId, Guid member, OperatorAvailability row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (row.State == OperatorAvailabilityState.Available
            || await tasks.FindInProgressOfMemberAsync(tenantId, member, cancellationToken) is not { } current)
        {
            return;
        }

        if (await tasks.LockAsync(tenantId, current.Id, cancellationToken)
            && await tasks.GetAsync(tenantId, current.Id, cancellationToken) is { } task
            && task.ClaimedByMemberId == member)
        {
            task.ExtendLeaseTo(now);
        }
    }
}
