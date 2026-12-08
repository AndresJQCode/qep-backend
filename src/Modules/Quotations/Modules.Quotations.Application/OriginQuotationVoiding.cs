using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Anular un pedido anula la cotización de la que salió (decisión del owner, 2026-12-07). Es el paso que
/// comparten todos los caminos de anulación; cada uno lo llama después de que su dominio aceptó anular el
/// pedido y antes de su propio guardado, así que las dos cosas quedan en la misma unidad de trabajo.
/// </summary>
internal static class OriginQuotationVoiding
{
    public const string AuditAction = "quotation.quotation.voided";

    /// <summary>Si el pedido nació de una cotización, la anula en la misma unidad de trabajo (decisión del owner 2026-12-07). No
    /// guarda. Devuelve true si la anuló; false si el pedido no tiene cotización o la cotización no cambió.
    /// <paramref name="auditActorId"/> null audita como integración.</summary>
    public static async Task<bool> ApplyAsync(
        IQuotationRepository quotations,
        IQuotationAuditPublisher auditPublisher,
        Guid tenantId,
        Order order,
        MemberId? voidedBy,
        Guid? auditActorId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (order.QuotationId is not { } quotationId)
        {
            return false;
        }

        // La FK orders.quotation_id es Restrict: un pedido no puede apuntar a una cotización que no existe.
        var quotation = await quotations.FindAsync(tenantId, quotationId, cancellationToken)
            ?? throw new InvalidOperationException("The order points to a quotation that does not exist.");
        if (!quotation.VoidForCancelledOrder(voidedBy, now))
        {
            return false;
        }

        quotations.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Voided,
            voidedBy,
            QuotationChangeSummary.VoidedByOrderCancellation(order.OrderNumber),
            now));

        if (auditActorId is { } actor)
        {
            auditPublisher.Publish(tenantId, actor, AuditAction, quotation.Id.ToString(), "success", now);
        }
        else
        {
            auditPublisher.PublishByIntegration(tenantId, AuditAction, quotation.Id.ToString(), "success", now);
        }

        return true;
    }
}
