using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Los ajustes de Compras del tenant como la pantalla los dibuja (spec 2026-12-03). Sin fila, <c>autoConfirmOnSend = false</c> y
/// <c>version = 0</c>, que es justo lo que el primer <c>PUT</c> manda de vuelta para crearla. La versión es de la fila entera y va
/// en el cuerpo, no en <c>If-Match</c>: es lo que el formulario ya tiene a la mano.
/// </summary>
public sealed record PurchasesSettingsDto(bool AutoConfirmOnSend, long Version)
{
    public static PurchasesSettingsDto Defaults { get; } = new(false, 0);

    public static PurchasesSettingsDto Of(PurchasesSettings? settings) =>
        settings is null ? Defaults : new(settings.AutoConfirmOnSend, settings.Version);
}

public sealed record GetPurchasesSettingsQuery(Guid TenantId) : IQuery<PurchasesSettingsDto>;

/// <summary>
/// <c>GET /purchases/settings</c>: lo lee quien ve órdenes (<c>purchases.order.read</c>), porque la pantalla de órdenes necesita
/// saber si el ajuste está encendido para explicar por qué no hay botón «Confirmar». Sin fila, los valores por defecto.
/// </summary>
public sealed class GetPurchasesSettingsHandler(
    IExecutionContext executionContext,
    IPurchasesSettingsRepository settings)
    : IQueryHandler<GetPurchasesSettingsQuery, PurchasesSettingsDto>
{
    public async Task<PurchasesSettingsDto> HandleAsync(GetPurchasesSettingsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderRead);

        return PurchasesSettingsDto.Of(await settings.FindAsync(query.TenantId, cancellationToken));
    }
}

/// <summary>El cuerpo de <c>PUT /purchases/settings</c>. <c>Version = 0</c> crea la fila; sin versión, 422.</summary>
public sealed record UpdatePurchasesSettingsRequest(bool AutoConfirmOnSend, long? Version);

// Se llama Version y no ExpectedVersion: el mapa errors del 422 usa el nombre de la propiedad, y el formulario lo busca por el
// campo del cuerpo.
public sealed record UpdatePurchasesSettingsCommand(Guid TenantId, bool AutoConfirmOnSend, long? Version)
    : ICommand<PurchasesSettingsDto>
{
    public static UpdatePurchasesSettingsCommand From(Guid tenantId, UpdatePurchasesSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.AutoConfirmOnSend, request.Version);
    }
}

/// <summary>
/// La versión es obligatoria: sin ella no hay forma de saber si el formulario leyó la fila actual. El dominio da el código y el
/// validador da el campo (422 <c>validation.failed</c> con el mapa <c>errors</c>).
/// </summary>
public sealed class UpdatePurchasesSettingsValidator : AbstractValidator<UpdatePurchasesSettingsCommand>
{
    public UpdatePurchasesSettingsValidator() =>
        RuleFor(command => command.Version).NotNull().GreaterThanOrEqualTo(0);
}

/// <summary>
/// Cambia el ajuste «confirmar al enviar». Permiso <c>purchases.settings.manage</c>. Va en una transacción con la fila bloqueada
/// (<see cref="IPurchasesSettingsRepository.FindForUpdateAsync"/>): una versión distinta de la actual es 412
/// <c>concurrency.conflict</c> sin tocar nada, y sin fila <c>version = 0</c> la crea. Dos altas a la vez chocan en la clave primaria
/// y <c>PurchasesUnitOfWork</c> la traduce al mismo 412, nunca a 500. Repetir el mismo valor es 200 sin subir la versión y sin
/// auditar. La auditoría va en el mismo guardado que el cambio.
/// </summary>
public sealed class UpdatePurchasesSettingsHandler(
    IExecutionContext executionContext,
    IClock clock,
    IPurchasesSettingsRepository settings,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    IValidator<UpdatePurchasesSettingsCommand> validator)
    : ICommandHandler<UpdatePurchasesSettingsCommand, PurchasesSettingsDto>
{
    private static readonly string[] ChangedFields = ["autoConfirmOnSend"];

    public async Task<PurchasesSettingsDto> HandleAsync(UpdatePurchasesSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.SettingsManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // Sin confirmar la transacción, liberarla deshace todo: un 412 no deja nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        if ((row?.Version ?? 0) != command.Version)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The purchases settings changed after they were loaded.");
        }

        var now = clock.UtcNow;
        bool changed;
        if (row is null)
        {
            row = PurchasesSettings.Create(command.TenantId, command.AutoConfirmOnSend, now);
            settings.Add(row);
            changed = true;
        }
        else
        {
            changed = row.SetAutoConfirmOnSend(command.AutoConfirmOnSend, now);
        }

        if (changed)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SettingsUpdated,
                PurchasesAuditActions.Resources.PurchasesSettings,
                command.TenantId.ToString(),
                "success",
                ChangedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return PurchasesSettingsDto.Of(row);
    }
}
