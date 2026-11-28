using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Specs T4 §5.7 y WMS 2026-11-28 §4.7. <b>Un solo ajuste por empresa</b> en <c>wms.settings</c>, con un <c>GET</c> y un <c>PUT</c> por
/// sección (decisión del owner): <c>PUT /settings/receiving</c> y <c>PUT /settings/task-push</c>, los dos con la <c>version</c> de la
/// fila entera. The tenant's <c>wms.settings</c> row as the screen draws it. A
/// tenant without a row gets every switch at its default and <c>version = 0</c>, which is what the first <c>PUT</c> sends back to create it.
/// <see cref="UrgentFreeTaskPush"/> travels by name (<c>Off</c> or <c>WarehouseOperators</c>), like the other enums: the dictionary is
/// the screen's. <see cref="ReceivingEnabled"/> is the stored switch, not the effective gate (that one also asks for the <c>wms</c> module).
/// </summary>
public sealed record WmsSettingsDto(bool ReceivingEnabled, string UrgentFreeTaskPush, long Version)
{
    public static WmsSettingsDto Defaults { get; } = new(false, nameof(UrgentFreeTaskPushMode.Off), 0);

    public static WmsSettingsDto Of(WmsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new(settings.ReceivingEnabled, settings.UrgentFreeTaskPush.ToString(), settings.Version);
    }
}

public sealed record GetWmsSettingsQuery(Guid TenantId) : IQuery<WmsSettingsDto>;

/// <summary><c>GET /settings</c>: lo lee quien ve documentos (<c>wms.document.read</c>; la app lo usa para mostrar u ocultar «Recibir» y
/// el interruptor del push). Sin fila, los valores por defecto y versión <c>0</c>.</summary>
public sealed class GetWmsSettingsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings)
    : IQueryHandler<GetWmsSettingsQuery, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(GetWmsSettingsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        var row = await settings.FindAsync(query.TenantId, cancellationToken);
        return row is null ? WmsSettingsDto.Defaults : WmsSettingsDto.Of(row);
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
        return WmsSettingsDto.Of(row);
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

        return WmsSettingsDto.Of(saved);
    }
}
