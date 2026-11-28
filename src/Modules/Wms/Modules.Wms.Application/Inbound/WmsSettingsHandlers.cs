using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Los ajustes del WMS de una empresa, como la pantalla los dibuja (spec T4 §5.7). <b>Un solo ajuste por empresa</b> en
/// <c>wms.settings</c>, compartido con la tarjeta del aviso en vivo (FCM, B2w1bi9b): esa rama suma <c>UrgentFreeTaskPush</c> (columna
/// <c>urgent_free_task_push</c>) a <b>este mismo DTO, a este mismo <c>GetWmsSettingsHandler</c></b> y su <c>PUT /settings/task-push</c> a
/// <c>SettingsEndpoints</c>; no crea otra ruta de lectura. Sin fila, los valores por defecto (recepción apagada) y <c>Version = 0</c>, que es
/// lo que el primer <c>PUT</c> manda de vuelta para crearla. <see cref="ReceivingEnabled"/> es el interruptor guardado, no la compuerta
/// efectiva (esa además pide el módulo <c>wms</c>).
/// </summary>
public sealed record WmsSettingsDto(bool ReceivingEnabled, long Version)
{
    public static WmsSettingsDto Defaults { get; } = new(false, 0);

    public static WmsSettingsDto Of(WmsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new(settings.ReceivingEnabled, settings.Version);
    }
}

public sealed record GetWmsSettingsQuery(Guid TenantId) : IQuery<WmsSettingsDto>;

/// <summary><c>GET /settings</c>: lo lee quien ve documentos (la app lo usa para mostrar u ocultar «Recibir»). Sin fila, recepción
/// apagada y versión <c>0</c>.</summary>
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
