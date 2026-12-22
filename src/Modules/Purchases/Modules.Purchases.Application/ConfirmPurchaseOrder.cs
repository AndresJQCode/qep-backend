using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ConfirmPurchaseOrderCommand(
    Guid TenantId,
    Guid OrderId,
    long ExpectedVersion,
    IReadOnlyList<PurchaseOrderLineConfirmationInput> Lines)
    : ICommand<PurchaseOrderDetailDto>;

/// <summary>
/// D-9: cantidad confirmada ≥ 0 (0 rechaza la línea) y costo confirmado &gt; 0 siempre, también en la rechazada. El dominio no
/// mira signos, así que es acá o en ningún lado. Los dos valores tienen que caber en su columna, como en el alta
/// (<see cref="PurchaseOrderWriteRules"/>).
/// </summary>
public sealed class ConfirmPurchaseOrderValidator : AbstractValidator<ConfirmPurchaseOrderCommand>
{
    public ConfirmPurchaseOrderValidator()
    {
        RuleForEach(command => command.Lines).ChildRules(line =>
        {
            line.RuleFor(input => input.ConfirmedQuantity)
                .GreaterThanOrEqualTo(0m)
                .PrecisionScale(PurchaseOrderWriteRules.QuantityPrecision, PurchaseOrderWriteRules.Scale, ignoreTrailingZeros: true);
            line.RuleFor(input => input.ConfirmedUnitCost)
                .GreaterThan(0m)
                .PrecisionScale(PurchaseOrderWriteRules.CostPrecision, PurchaseOrderWriteRules.Scale, ignoreTrailingZeros: true);
        });
    }
}

/// <summary>
/// Registra lo que confirmó el proveedor. El cuerpo trae cada línea de la orden exactamente una vez: si falta una, se repite o
/// trae una ajena, 422 <c>confirm_lines_mismatch</c> antes de tocar nada (ni estado ni versión).
/// </summary>
public sealed class ConfirmPurchaseOrderHandler(
    IExecutionContext executionContext,
    IMembershipDirectory membershipDirectory,
    IClock clock,
    IPurchaseOrderRepository orders,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    SupplierCostRecorder costRecorder,
    PurchaseOrderComposer composer,
    IValidator<ConfirmPurchaseOrderCommand> validator)
    : ICommandHandler<ConfirmPurchaseOrderCommand, PurchaseOrderDetailDto>
{
    private static readonly string[] ConfirmedFields = ["status", "lines"];

    public async Task<PurchaseOrderDetailDto> HandleAsync(ConfirmPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        var memberId = await PurchasesAuthorization.ResolveMemberAsync(
            executionContext, membershipDirectory, command.TenantId, cancellationToken);
        var order = await orders.GetAsync(command.TenantId, new PurchaseOrderId(command.OrderId), cancellationToken)
            ?? throw PurchasesConflicts.NotFound(command.OrderId);
        PurchasesConflicts.EnsureVersion(order, command.ExpectedVersion);
        PurchasesConflicts.EnsureAllowed(order, PurchaseOrderAction.Confirm);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var lines = command.Lines ?? [];
        var bodyIds = lines.Select(line => line.LineId).ToList();
        var matches = bodyIds.Count == order.Lines.Count
            && bodyIds.Distinct().Count() == bodyIds.Count
            && order.Lines.All(line => bodyIds.Contains(line.Id));
        if (!matches)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.ConfirmLinesMismatch, "The confirmation must bring every line of the order exactly once.");
        }

        var now = clock.UtcNow;
        // Tarjeta 615, CA-3: el costo confirmado va al vínculo del proveedor en la misma transacción que la confirmación, con el candado
        // de cada variante tomado antes. Sin confirmar la transacción, liberarla deshace todo.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        order.Confirm(
            lines.Select(line => new PurchaseOrderLineConfirmation(line.LineId, line.ConfirmedQuantity, line.ConfirmedUnitCost)).ToList(),
            memberId,
            now);
        await costRecorder.RecordAsync(order, now, cancellationToken);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.Confirmed,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            ConfirmedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await composer.DetailAsync(order, cancellationToken);
    }
}
