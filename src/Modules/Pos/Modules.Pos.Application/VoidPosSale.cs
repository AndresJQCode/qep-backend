using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application;

public sealed record VoidPosSaleCommand(Guid TenantId, Guid SaleId, string? Reason) : ICommand<PosSaleResponse>;

public sealed class VoidPosSaleValidator : AbstractValidator<VoidPosSaleCommand>
{
    public VoidPosSaleValidator()
    {
        RuleFor(command => command.Reason)
            .Must(reason => reason is not null
                && reason.Trim().Length is >= PosLimits.VoidReasonMinLength and <= PosLimits.VoidReasonMaxLength)
            .WithMessage("The void reason must have between 3 and 500 characters.");
    }
}

/// <summary>
/// Anula quien tenga pos.sale.void (hoy sólo admin), no hace falta ser el cajero. La caja de la
/// venta puede estar abierta o cerrada: qué pasa con su arqueo lo decide CashSession.RegisterVoid
/// (spec 2026-12-08). Si la venta cobró una cuenta de mesa abierta, lo que pagó vuelve a faltar (spec 913). No pide la capacidad
/// restaurant: anular tiene que servir aunque se apague.
/// </summary>
public sealed class VoidPosSaleHandler(
    IPosSaleRepository sales,
    ICashSessionRepository sessions,
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IPosSaleEventPublisher saleEvents,
    IRestaurantRealtime realtime,
    IPosCashierLookup cashiers,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
    IValidator<VoidPosSaleCommand> validator)
    : ICommandHandler<VoidPosSaleCommand, PosSaleResponse>
{
    public async Task<PosSaleResponse> HandleAsync(VoidPosSaleCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, PosPermissions.SaleVoid);
        // El id vacío de la ruta es un id que no existe: 404, no el 422 del value object.
        if (command.SaleId == Guid.Empty)
        {
            throw PosNotFound.Sale(command.SaleId);
        }

        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await PosCashierResolver.ResolveAsync(membershipDirectory, executionContext, command.TenantId, cancellationToken);

        var saleId = new PosSaleId(command.SaleId);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // La venta se lee DESPUÉS del candado de la cuenta: no tiene versión propia, así que leerla antes dejaría que dos
        // anulaciones a la vez la vieran sin anular y devolvieran dos veces lo pagado. La proyección no la rastrea.
        var check = await sales.FindTableCheckIdAsync(command.TenantId, saleId, cancellationToken) is { } checkId
            ? await checks.FindWithRoundsAsync(command.TenantId, checkId, forUpdate: true, cancellationToken)
            : null;
        var sale = await sales.FindAsync(command.TenantId, saleId, cancellationToken)
            ?? throw PosNotFound.Sale(command.SaleId);
        var session = await sessions.FindAsync(command.TenantId, sale.CashSessionId, cancellationToken)
            ?? throw new InvalidOperationException($"Sale '{sale.Id}' points to a missing cash session.");

        var now = clock.UtcNow;
        sale.Void(command.Reason!, member, now);   // already_voided primero (paso 3)
        session.RegisterVoid(sale, now);           // la caja cerrada no cambia su arqueo
        var returned = check is not null && check.ReturnPayment(sale);
        saleEvents.PublishVoided(sale, now);
        auditPublisher.Publish(
            command.TenantId, executionContext.SubjectId, "pos.sale.voided", "pos_sale",
            sale.Id.ToString(), "success", returned ? [$"check:{check!.Id.Value}"] : [], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (returned)
        {
            await realtime.FloorChangedAsync(command.TenantId, check!.Id.Value);
        }

        return await PosSaleResponses.BuildAsync(sale, sessions, cashiers, tenantClock, cancellationToken);
    }
}
