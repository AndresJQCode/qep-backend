using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Crea una orden en <c>Draft</c> con su número y su auditoría <c>purchases.order.created</c> (tarjeta 617). Lo usan el alta
/// (<see cref="CreatePurchaseOrderHandler"/>) y <c>draft-lines</c> (<see cref="AddDraftLineHandler"/>) para que una orden nazca igual venga
/// de donde venga. <b>Va dentro de la transacción del llamador</b>: el número la exige (<see cref="IPurchaseOrderNumberGenerator"/>) y,
/// si algo falla después, el número vuelve con el resto.
/// </summary>
public sealed class PurchaseOrderCreator(
    IExecutionContext executionContext,
    IPurchaseOrderNumberGenerator numbers,
    IPurchaseOrderRepository orders,
    IPurchasesAuditPublisher auditPublisher)
{
    internal static readonly string[] WrittenFields = ["supplierId", "currency", "notes", "lines", "freight", "withholdings"];

    public async Task<PurchaseOrder> CreateAsync(
        Guid tenantId,
        Guid supplierId,
        string? notes,
        PurchaseOrderLineBuild build,
        Guid memberId,
        DateTimeOffset now,
        ManualCharges? charges,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(build);
        var sequence = await numbers.NextAsync(tenantId, cancellationToken);
        var order = PurchaseOrder.Create(
            tenantId,
            $"OC-{sequence:D4}",
            supplierId,
            build.SupplierTenantId,
            build.Currency,
            notes,
            build.Lines,
            memberId,
            now,
            build.ShowPrices,
            charges);
        orders.Add(order);
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.Created,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            WrittenFields,
            now);
        return order;
    }
}
