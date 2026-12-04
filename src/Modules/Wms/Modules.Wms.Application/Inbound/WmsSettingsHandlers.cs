using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Specs T4 §5.7 y WMS 2026-11-28 §4.7. <b>Un solo ajuste por empresa</b> en <c>wms.settings</c>, con un <c>GET</c> y un <c>PUT</c> por
/// sección (decisión del owner): <c>PUT /settings/receiving</c> y <c>PUT /settings/task-push</c>, los dos con la <c>version</c> de la
/// fila entera. The tenant's <c>wms.settings</c> row as the screen draws it. A
/// tenant without a row gets every switch at its default and <c>version = 0</c>, which is what the first <c>PUT</c> sends back to create it.
/// <see cref="UrgentFreeTaskPush"/> travels by name (<c>Off</c> or <c>WarehouseOperators</c>), like the other enums: the dictionary is
/// the screen's. <see cref="ReceivingEnabled"/> is the stored switch, not the effective gate (that one also asks for the <c>wms</c> module).
/// <para>Spec 2026-11-30 §7.2 (R2): <see cref="AssignmentModes"/> trae <b>todos</b> los tipos de tarea, en el orden del enum, aunque no
/// tengan fila (valen <c>Free</c>): es una colección de tamaño fijo y la app pinta «Otros procesos» desde ella, nunca desde una lista
/// propia. <see cref="SignalLostMinutes"/> e <see cref="InactivityMinutes"/> son los umbrales del tenant (el segundo lo cuenta el
/// celular). La <c>version</c> sigue siendo la de la fila entera: cambiar modos o umbrales también la sube.</para>
/// <para>Spec 2026-12-01 §7.2: <see cref="ShiftGraceMinutes"/> y <see cref="MaxShiftMinutes"/> son la tolerancia tras el fin del turno y
/// la duración máxima de un turno fuera de horario; sin fila, los del owner (30 y 600). Los usa la consola; la app no los necesita (lee
/// <c>closesAt</c> y <c>warnAt</c> ya calculados).</para>
/// <para>Spec T7 §5.9 (O-4): <see cref="PartialDispatchEnabled"/> es el interruptor del despacho parcial; sin fila, apagado. La pantalla del pedido
/// no lo lee: <c>allowedActions</c> ya dice si <c>acceptShort</c> se puede.</para>
/// </summary>
public sealed record WmsSettingsDto(
    bool ReceivingEnabled,
    string UrgentFreeTaskPush,
    IReadOnlyList<AssignmentModeDto> AssignmentModes,
    short SignalLostMinutes,
    short InactivityMinutes,
    short ShiftGraceMinutes,
    short MaxShiftMinutes,
    long Version,
    bool PartialDispatchEnabled = false)
{
    public static WmsSettingsDto Defaults { get; } = new(
        false,
        nameof(UrgentFreeTaskPushMode.Off),
        ModesOf(new Dictionary<WarehouseTaskType, TaskAssignmentMode>()),
        WmsSettings.DefaultSignalLostMinutes,
        WmsSettings.DefaultInactivityMinutes,
        WmsSettings.DefaultShiftGraceMinutes,
        WmsSettings.DefaultMaxShiftMinutes,
        0);

    /// <summary>La fila y los modos configurados del tenant. Sin fila de ajustes no puede haber modos (cuelgan de ella con su FK), así
    /// que <c>settings = null</c> es siempre <see cref="Defaults"/>.</summary>
    public static WmsSettingsDto Of(WmsSettings? settings, IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);

        return settings is null
            ? Defaults
            : new(
                settings.ReceivingEnabled,
                settings.UrgentFreeTaskPush.ToString(),
                ModesOf(modes),
                settings.SignalLostMinutes,
                settings.InactivityMinutes,
                settings.ShiftGraceMinutes,
                settings.MaxShiftMinutes,
                settings.Version,
                settings.PartialDispatchEnabled);
    }

    private static List<AssignmentModeDto> ModesOf(IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode> modes) =>
        [.. AssignmentModePolicy.Resolve(modes).Select(pair => new AssignmentModeDto(pair.Key.ToString(), pair.Value.ToString()))];
}

/// <summary>El modo de un tipo de tarea, los dos por nombre (D-1).</summary>
public sealed record AssignmentModeDto(string Type, string Mode);

public sealed record GetWmsSettingsQuery(Guid TenantId) : IQuery<WmsSettingsDto>;

/// <summary><c>GET /settings</c>: lo lee quien ve documentos (<c>wms.document.read</c>; la app lo usa para mostrar u ocultar «Recibir» y
/// el interruptor del push). Sin fila, los valores por defecto y versión <c>0</c>.</summary>
public sealed class GetWmsSettingsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    ITaskAssignmentModeRepository modes)
    : IQueryHandler<GetWmsSettingsQuery, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(GetWmsSettingsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        var row = await settings.FindAsync(query.TenantId, cancellationToken);
        return row is null ? WmsSettingsDto.Defaults : WmsSettingsDto.Of(row, await modes.FindAsync(query.TenantId, cancellationToken));
    }
}

/// <summary>Lo que el cliente leyó de <c>GET /settings</c>: <c>Version = 0</c> crea la fila (todavía no había). Va en el cuerpo y no en
/// <c>If-Match</c>: es lo que el formulario ya tiene a la mano.</summary>
public sealed record UpdateReceivingSettingRequest(bool ReceivingEnabled, long Version);

public sealed record UpdateReceivingSettingCommand(Guid TenantId, bool ReceivingEnabled, long Version) : ICommand<WmsSettingsDto>
{
    public static UpdateReceivingSettingCommand From(Guid tenantId, UpdateReceivingSettingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.ReceivingEnabled, request.Version);
    }
}

public sealed class UpdateReceivingSettingValidator : AbstractValidator<UpdateReceivingSettingCommand>
{
    public UpdateReceivingSettingValidator() => RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
}

/// <summary>422 <c>wms.settings.receiving_has_open_documents</c>: apagar la recepción con documentos de entrada abiertos dejaría lo
/// que se está contando sin cómo cerrarse (spec T3a §5.1). <c>openDocumentCount</c> viaja en el problema: la pantalla dice cuántos son
/// sin pedir la lista. Extiende <see cref="DomainException"/> y no <c>WmsDomainException</c>, que es sellada; el mapeo central da el
/// mismo 422.</summary>
public sealed class ReceivingHasOpenDocumentsException(int openDocumentCount)
    : DomainException(
        WmsErrorCodes.SettingsReceivingHasOpenDocuments,
        "Hay documentos de entrada abiertos: ciérralos o descártalos antes de apagar la recepción."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["openDocumentCount"] = openDocumentCount,
    };
}

/// <summary>
/// Enciende o apaga la recepción con el WMS de la empresa (spec T4 §5.7). Permiso <c>wms.warehouse.manage</c>. La versión va en el
/// cuerpo (<see cref="WmsVersions.Ensure"/>, 412); sin fila, <c>version = 0</c> la crea y una carrera por crearla la frena la clave
/// primaria (<c>WmsUnitOfWork</c> la traduce a 412). Apagar con documentos abiertos es 422. Repetir el mismo valor es 200 sin subir
/// la versión y sin auditar. La auditoría va en la misma transacción que el cambio. <b>Encender cambia a la vez el «Recibir» manual de
/// Compras</b> (T3a §5.6): pasa a 422 <c>purchases.order.receive_by_wms</c> para toda la empresa.
/// </summary>
public sealed class UpdateReceivingSettingHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    IInboundDocumentRepository documents,
    ITaskAssignmentModeRepository modes,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateReceivingSettingCommand> validator)
    : ICommandHandler<UpdateReceivingSettingCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateReceivingSettingCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // El mismo candado que toma OpenInboundDocument: sin él, apagar y abrir un documento a la vez podía dejar un documento Open con la
        // recepción apagada (ninguno veía lo que el otro todavía no había confirmado). Va antes de leer la fila y de contar los abiertos.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(ReceivingGate.ToggleLockKey(command.TenantId), cancellationToken);

        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsVersions.Ensure(row?.Version ?? 0, command.Version);

        var now = clock.UtcNow;
        var before = row?.ReceivingEnabled ?? false;
        bool changed;
        if (row is null)
        {
            row = WmsSettings.Create(command.TenantId, command.ReceivingEnabled, now);
            settings.Add(row);
            changed = true;
        }
        else if (command.ReceivingEnabled)
        {
            changed = row.Enable(now);
        }
        else
        {
            // Sólo apagar una recepción encendida mira los documentos: apagar la apagada no cambia nada.
            if (row.ReceivingEnabled && await documents.CountOpenAsync(command.TenantId, cancellationToken) is var open and > 0)
            {
                throw new ReceivingHasOpenDocumentsException(open);
            }

            changed = row.Disable(now);
        }

        if (changed)
        {
            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                SettingsUpdated,
                Resources.Settings,
                command.TenantId.ToString(),
                new Dictionary<string, string?>
                {
                    ["receivingEnabled"] = row.ReceivingEnabled ? "true" : "false",
                    ["previousReceivingEnabled"] = before ? "true" : "false",
                },
                now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return WmsSettingsDto.Of(row, await modes.FindAsync(command.TenantId, cancellationToken));
    }
}

/// <summary>Spec T7 §5.9: el cuerpo de <c>PUT /settings/dispatch</c>. <c>Version = 0</c> crea la fila, como <c>/settings/receiving</c>.</summary>
public sealed record UpdateDispatchSettingRequest(bool PartialDispatchEnabled, long Version);

public sealed record UpdateDispatchSettingCommand(Guid TenantId, bool PartialDispatchEnabled, long Version) : ICommand<WmsSettingsDto>
{
    public static UpdateDispatchSettingCommand From(Guid tenantId, UpdateDispatchSettingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.PartialDispatchEnabled, request.Version);
    }
}

public sealed class UpdateDispatchSettingValidator : AbstractValidator<UpdateDispatchSettingCommand>
{
    public UpdateDispatchSettingValidator() => RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
}

/// <summary>
/// Spec T7 §5.9 (O-4): enciende o apaga el despacho parcial de la empresa. Permiso <c>wms.warehouse.manage</c>; la versión va en el cuerpo (412 si
/// es vieja, <c>0</c> crea la fila; dos creaciones a la vez chocan en <c>PK_settings</c>, el mismo 412). Repetir el mismo valor es 200 sin subir
/// la versión ni auditar. Apagarlo no toca pedidos ya aceptados como parciales.
/// </summary>
public sealed class UpdateDispatchSettingHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    ITaskAssignmentModeRepository modes,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateDispatchSettingCommand> validator)
    : ICommandHandler<UpdateDispatchSettingCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateDispatchSettingCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsVersions.Ensure(row?.Version ?? 0, command.Version);
        var now = clock.UtcNow;
        bool changed;
        if (row is null)
        {
            row = WmsSettings.CreateWithPartialDispatch(command.TenantId, command.PartialDispatchEnabled, now);
            settings.Add(row);
            changed = true;
        }
        else
        {
            changed = row.SetPartialDispatch(command.PartialDispatchEnabled, now);
        }

        if (changed)
        {
            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                SettingsUpdated,
                Resources.Settings,
                command.TenantId.ToString(),
                new Dictionary<string, string?> { ["partialDispatchEnabled"] = row.PartialDispatchEnabled ? "true" : "false" },
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return WmsSettingsDto.Of(row, await modes.FindAsync(command.TenantId, cancellationToken));
    }
}

/// <summary>Body of <c>PUT …/wms/settings/task-push</c>. A missing <c>version</c> is read as <c>0</c>: the same 412 as a stale one once the
/// row exists, and the creation when it does not.</summary>
public sealed record UpdateTaskPushRequest(string? UrgentFreeTaskPush, long Version);

public sealed record UpdateTaskPushSettingCommand(Guid TenantId, string UrgentFreeTaskPush, long Version) : ICommand<WmsSettingsDto>
{
    public static UpdateTaskPushSettingCommand From(Guid tenantId, UpdateTaskPushRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.UrgentFreeTaskPush ?? string.Empty, request.Version);
    }
}

public sealed class UpdateTaskPushSettingValidator : AbstractValidator<UpdateTaskPushSettingCommand>
{
    public UpdateTaskPushSettingValidator()
    {
        RuleFor(command => command.UrgentFreeTaskPush)
            .Must(value => UrgentFreeTaskPushModes.TryParse(value, out _))
            .OverridePropertyName("urgentFreeTaskPush")
            .WithMessage("El valor debe ser Off o WarehouseOperators.");
    }
}

/// <summary>
/// Changing the switch needs <c>wms.task.manage</c> (the supervisor's permission). The row's <c>version</c> comes in the body, like the
/// other WMS writes: <c>0</c> creates the row, anything else must be the current one (412). Two requests creating it at once lose to the
/// primary key, which <c>WmsUnitOfWork</c> turns into the same 412. The audit entry commits atomically with the change.
/// </summary>
public sealed class UpdateTaskPushSettingHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    ITaskAssignmentModeRepository modes,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateTaskPushSettingCommand> validator)
    : ICommandHandler<UpdateTaskPushSettingCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateTaskPushSettingCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.TaskManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        // The validator already refused anything else; the check keeps the handler honest if it is ever called without it.
        if (!UrgentFreeTaskPushModes.TryParse(command.UrgentFreeTaskPush, out var mode))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "The task push mode is not valid.");
        }

        var now = clock.UtcNow;
        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsSettings saved;
        if (row is null)
        {
            WmsVersions.Ensure(0, command.Version);
            saved = WmsSettings.CreateWithTaskPush(command.TenantId, mode, now);
            settings.Add(saved);
        }
        else
        {
            WmsVersions.Ensure(row.Version, command.Version);
            row.SetUrgentFreeTaskPush(mode, now);
            saved = row;
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            SettingsUpdated,
            Resources.Settings,
            command.TenantId.ToString(),
            new Dictionary<string, string?> { ["urgentFreeTaskPush"] = saved.UrgentFreeTaskPush.ToString() },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return WmsSettingsDto.Of(saved, await modes.FindAsync(command.TenantId, cancellationToken));
    }
}

/// <summary>Un tipo y su modo en el cuerpo de <c>PUT /settings/assignment</c>, los dos por nombre.</summary>
public sealed record AssignmentModeRequest(string? Type, string? Mode);

/// <summary>
/// Body of <c>PUT …/wms/settings/assignment</c> (spec 2026-11-30 §7.2). Every part is optional: a type that does not come keeps its mode (a
/// new type never breaks an old console) and a threshold that does not come keeps its value. The thresholds come as <c>int</c> so that a
/// value out of range is a 422 with the field, not a binding error. A missing <c>version</c> is <c>0</c>, as in the other sections.
/// </summary>
public sealed record UpdateAssignmentSettingsRequest(
    IReadOnlyList<AssignmentModeRequest>? AssignmentModes, int? SignalLostMinutes, int? InactivityMinutes, long Version);

public sealed record UpdateAssignmentSettingsCommand(
    Guid TenantId, IReadOnlyList<AssignmentModeRequest> AssignmentModes, int? SignalLostMinutes, int? InactivityMinutes, long Version)
    : ICommand<WmsSettingsDto>
{
    public static UpdateAssignmentSettingsCommand From(Guid tenantId, UpdateAssignmentSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.AssignmentModes ?? [], request.SignalLostMinutes, request.InactivityMinutes, request.Version);
    }
}

/// <summary>Spec §7.2: un tipo desconocido o repetido es <c>errors["assignmentModes[i].type"]</c>; un modo desconocido,
/// <c>errors["assignmentModes[i].mode"]</c>; un umbral fuera de rango, <c>errors["signalLostMinutes"]</c> o
/// <c>errors["inactivityMinutes"]</c>. Nombres exactos, como el resto de enums.</summary>
public sealed class UpdateAssignmentSettingsValidator : AbstractValidator<UpdateAssignmentSettingsCommand>
{
    public UpdateAssignmentSettingsValidator()
    {
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);

        RuleFor(command => command.AssignmentModes).Custom((items, context) =>
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (item is null)
                {
                    context.AddFailure($"assignmentModes[{index}].type", "Cada elemento necesita un tipo y un modo.");
                    continue;
                }

                if (item.Type is null || !Enum.GetNames<WarehouseTaskType>().Contains(item.Type, StringComparer.Ordinal))
                {
                    context.AddFailure(
                        $"assignmentModes[{index}].type",
                        $"El tipo debe ser uno de: {string.Join(", ", Enum.GetNames<WarehouseTaskType>())}.");
                }
                else if (!seen.Add(item.Type))
                {
                    context.AddFailure($"assignmentModes[{index}].type", "El tipo está repetido.");
                }

                if (!TaskAssignmentModes.TryParse(item.Mode, out _))
                {
                    context.AddFailure($"assignmentModes[{index}].mode", "El modo debe ser Automatic, Manual o Free.");
                }
            }
        });

        RuleFor(command => command.SignalLostMinutes)
            .InclusiveBetween(WmsSettings.MinSignalLostMinutes, WmsSettings.MaxSignalLostMinutes)
            .When(command => command.SignalLostMinutes is not null)
            .OverridePropertyName("signalLostMinutes")
            .WithMessage($"Los minutos sin señal van de {WmsSettings.MinSignalLostMinutes} a {WmsSettings.MaxSignalLostMinutes}.");

        RuleFor(command => command.InactivityMinutes)
            .InclusiveBetween(WmsSettings.MinInactivityMinutes, WmsSettings.MaxInactivityMinutes)
            .When(command => command.InactivityMinutes is not null)
            .OverridePropertyName("inactivityMinutes")
            .WithMessage($"Los minutos de inactividad van de {WmsSettings.MinInactivityMinutes} a {WmsSettings.MaxInactivityMinutes}.");
    }
}

/// <summary>
/// <c>PUT /settings/assignment</c> (spec 2026-11-30 §7.2, R2): modos por tipo y umbrales del tenant, con <c>wms.task.manage</c>. La versión es
/// la de la fila de <c>wms.settings</c> (<c>0</c> la crea; vieja, 412; dos creaciones a la vez chocan en <c>PK_settings</c>, el mismo 412). Los
/// modos viven en <c>wms.task_assignment_modes</c> pero los protege esa misma versión: el handler la sube <b>una vez</b> si cambió un umbral
/// o el modo efectivo de algún tipo. Repetir lo mismo es 200 sin subirla y sin auditar. La auditoría atómica (<c>wms.settings.updated</c>)
/// lleva sólo los campos cambiados. Pasar un tipo a <c>Automatic</c> todavía no despierta a nadie: el motor llega con R4, y hasta entonces
/// «Siguiente tarea» trata ese tipo como <c>Manual</c> (sólo lo asignado).
/// </summary>
public sealed class UpdateAssignmentSettingsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    ITaskAssignmentModeRepository modes,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateAssignmentSettingsCommand> validator)
    : ICommandHandler<UpdateAssignmentSettingsCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateAssignmentSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.TaskManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var now = clock.UtcNow;
        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsVersions.Ensure(row?.Version ?? 0, command.Version);

        var created = row is null;
        if (row is null)
        {
            row = WmsSettings.Create(command.TenantId, now);
            settings.Add(row);
        }

        var changed = new Dictionary<string, string?>();
        var signalLost = (short)(command.SignalLostMinutes ?? row.SignalLostMinutes);
        var inactivity = (short)(command.InactivityMinutes ?? row.InactivityMinutes);
        var (signalBefore, inactivityBefore) = (row.SignalLostMinutes, row.InactivityMinutes);
        if (row.SetThresholds(signalLost, inactivity))
        {
            if (signalBefore != signalLost)
            {
                changed["signalLostMinutes"] = signalLost.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (inactivityBefore != inactivity)
            {
                changed["inactivityMinutes"] = inactivity.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        var existing = created
            ? new Dictionary<WarehouseTaskType, TaskAssignmentModeSetting>()
            : (await modes.ListForUpdateAsync(command.TenantId, cancellationToken)).ToDictionary(item => item.TaskType);
        foreach (var item in command.AssignmentModes)
        {
            // El validador ya rechazó un tipo o un modo desconocidos.
            var type = Enum.Parse<WarehouseTaskType>(item.Type!);
            if (!TaskAssignmentModes.TryParse(item.Mode, out var mode))
            {
                throw new ArgumentOutOfRangeException(nameof(command), "The assignment mode is not valid.");
            }

            var effective = existing.TryGetValue(type, out var stored) ? stored.Mode : AssignmentModePolicy.Default(type);
            if (stored is null)
            {
                // Revisión I-1: un tipo sin fila puesto en su valor por defecto no escribe nada. Ese caso no sube la versión, así que dos
                // PUT a la vez insertarían la misma fila y el segundo chocaría con la PK.
                if (effective != mode)
                {
                    modes.Add(TaskAssignmentModeSetting.Create(command.TenantId, type, mode));
                    existing[type] = TaskAssignmentModeSetting.Create(command.TenantId, type, mode);
                }
            }
            else
            {
                stored.Set(mode);
            }

            if (effective != mode)
            {
                changed[$"assignmentModes.{type}"] = mode.ToString();
            }
        }

        if (created || changed.Count > 0)
        {
            if (!created)
            {
                row.MarkChanged(now);
            }

            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                SettingsUpdated,
                Resources.Settings,
                command.TenantId.ToString(),
                changed,
                now);
        }

        if (created || changed.Count > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return WmsSettingsDto.Of(row, existing.ToDictionary(pair => pair.Key, pair => pair.Value.Mode));
    }
}
