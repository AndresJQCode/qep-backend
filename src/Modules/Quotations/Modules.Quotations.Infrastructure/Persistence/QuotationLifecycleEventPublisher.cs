using System.Globalization;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Escribe los eventos del ciclo de cotizaciones y pedidos como <see cref="QuotationsOutboxMessage"/>
/// del mismo <see cref="QuotationsDbContext"/>: salen con el <c>SaveChanges</c> del cambio o no salen.
/// Los nombres de los campos son contrato con Pipeline (<c>QuotationEventPayloads</c>) y, el de la
/// dirección de envío, con Shopify (<c>QuotationOrderEventPayloads</c>): camelCase y leídos por nombre. La correlación es el id de la cotización en los eventos de cotización y el id
/// del pedido en los de pedido.
/// </summary>
internal sealed class QuotationLifecycleEventPublisher(QuotationsDbContext dbContext) : IQuotationLifecycleEventPublisher
{
    internal const string SentEventName = "quotations.quotation.sent.v1";
    internal const string DeletedEventName = "quotations.quotation.deleted.v1";
    internal const string ConvertedEventName = "quotations.quotation.converted.v1";
    internal const string OrderCreatedEventName = "quotations.order.created.v1";
    internal const string OrderCancelledEventName = "quotations.order.cancelled.v1";
    internal const string OrderDeletedEventName = "quotations.order.deleted.v1";
    internal const string WholesaleApprovedEventName = "quotations.order.wholesale-approved.v1";
    internal const string WholesaleCancelledEventName = "quotations.order.wholesale-cancelled.v1";
    internal const string ShippingPartyChangedEventName = "quotations.order.shipping-party-changed.v1";
    internal const string OrderEditedEventName = "quotations.order.edited.v1";
    internal const string OrderPreparedEventName = "quotations.order.prepared.v1";
    internal const string OrderUnpreparedEventName = "quotations.order.unprepared.v1";
    internal const string OrderArchivedEventName = "quotations.order.archived.v1";
    internal const string OrderUnarchivedEventName = "quotations.order.unarchived.v1";

    public void PublishSent(Quotation quotation, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        Add(SentEventName, quotation.Id.Value, new SentPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ClientId, quotation.AdvisorId.Value,
            quotation.Total, quotation.Currency, occurredAt), occurredAt);
    }

    public void PublishDeleted(Quotation quotation, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        Add(DeletedEventName, quotation.Id.Value, new DeletedPayload(
            quotation.TenantId, quotation.Id.Value, occurredAt), occurredAt);
    }

    public void PublishConverted(Quotation quotation, Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        ArgumentNullException.ThrowIfNull(order);
        Add(ConvertedEventName, quotation.Id.Value, new ConvertedPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ClientId, quotation.AdvisorId.Value,
            quotation.Total, quotation.Currency, occurredAt, order.Id.Value, order.OrderNumber), occurredAt);
    }

    public void PublishOrderCreated(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderCreatedEventName, order.Id.Value, new OrderCreatedPayload(
            order.TenantId, order.Id.Value, order.OrderNumber, order.ClientId, order.AdvisorId.Value, order.Total,
            order.Currency, order.Source.ToString(), order.QuotationId?.Value, occurredAt,
            (int)order.Version, order.IsAwaitingWholesaleApproval, LinesOf(order)), occurredAt);
    }

    public void PublishOrderCancelled(Order order, bool fromPlatform, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderCancelledEventName, order.Id.Value, new OrderCancelledPayload(
            order.TenantId, order.Id.Value, order.QuotationId?.Value, order.Source.ToString(), occurredAt,
            order.Version, fromPlatform), occurredAt);
    }

    public void PublishOrderDeleted(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderDeletedEventName, order.Id.Value, new OrderDeletedPayload(
            order.TenantId, order.Id.Value, order.QuotationId?.Value, order.Version, occurredAt), occurredAt);
    }

    public void PublishShippingPartyChanged(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(ShippingPartyChangedEventName, order.Id.Value, new ShippingPartyChangedPayload(
            order.TenantId, order.Id.Value, order.Source.ToString(), occurredAt), occurredAt);
    }

    public void PublishWholesaleApproved(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        var (buyerTenantId, purchaseOrderId) = WholesaleLinkOf(order);
        Add(WholesaleApprovedEventName, order.Id.Value, new WholesaleApprovedPayload(
            order.TenantId, order.Id.Value, order.OrderNumber, buyerTenantId, purchaseOrderId, order.Currency,
            order.WholesaleApprovedAt ?? occurredAt,
            [.. WholesaleOrderEvents.ApprovedLines(order).Select(line => new WholesaleApprovedLinePayload(
                line.SourcePurchaseOrderLineId, line.VariantId, line.Code, line.Name, line.Quantity, line.UnitPrice,
                line.TaxPercentage, line.LineId, line.ProductKind, line.ChangeReason))],
            order.Version, occurredAt,
            // La foto de los totales del pedido aprobado (spec 2026-12-17 rama 1 R1): Compras la guarda y no recalcula.
            order.FreightSubtotal, order.FreightTaxAmount, order.AppliesVatSurplus, order.TaxAmount, order.Total,
            order.RetentionAmount, order.NetTotal,
            // DECISIÓN: el desglose sale de lo guardado en el pedido (AppliedWithholdings), la misma foto de la que sale
            // RetentionAmount, no de un veredicto recalculado: así el desglose suma exactamente lo que viaja como retención.
            [.. order.AppliedWithholdings.Select(withholding => new WholesaleApprovedWithholdingPayload(
                withholding.Name, withholding.Percentage, withholding.BaseAmount, withholding.Amount))],
            // Tarjeta 941: aparte de las finales, para que quien no las conozca no lea una línea de más.
            [.. WholesaleOrderEvents.RemovedLines(order).Select(line => new WholesaleRemovedLinePayload(
                line.SourcePurchaseOrderLineId, line.ChangeReason))]), occurredAt);
    }

    public void PublishWholesaleCancelled(Order order, bool byBuyer, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        var (buyerTenantId, purchaseOrderId) = WholesaleLinkOf(order);
        Add(WholesaleCancelledEventName, order.Id.Value, new WholesaleCancelledPayload(
            order.TenantId, order.Id.Value, buyerTenantId, purchaseOrderId, order.CancelledAt ?? occurredAt, byBuyer), occurredAt);
    }

    public void PublishOrderEdited(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderEditedEventName, order.Id.Value, new OrderEditedPayload(
            order.TenantId, order.Id.Value, order.Version, occurredAt, LinesOf(order)), occurredAt);
    }

    public void PublishOrderPrepared(Order order, string origin, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderPreparedEventName, order.Id.Value, new OrderPreparedPayload(
            order.TenantId, order.Id.Value, order.Version, occurredAt, origin, LinesOf(order)), occurredAt);
    }

    public void PublishOrderUnprepared(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderUnpreparedEventName, order.Id.Value, new OrderStockMarkPayload(
            order.TenantId, order.Id.Value, order.Version, occurredAt), occurredAt);
    }

    public void PublishOrderArchived(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderArchivedEventName, order.Id.Value, new OrderArchivedPayload(
            order.TenantId, order.Id.Value, order.Version, occurredAt, order.IsPrepared, LinesOf(order)), occurredAt);
    }

    public void PublishOrderUnarchived(Order order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        Add(OrderUnarchivedEventName, order.Id.Value, new OrderUnarchivedPayload(
            order.TenantId, order.Id.Value, order.Version, occurredAt, order.IsPrepared), occurredAt);
    }

    public void PublishProjectScopeSubmitted(Quotation quotation, MemberId submittedBy, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        Add(ProjectQuotationEventNames.ScopeSubmitted, quotation.Id.Value, new ProjectScopeSubmittedPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ProjectName ?? string.Empty,
            quotation.AdvisorId.Value, submittedBy.Value, quotation.Version, occurredAt, quotation.ProjectEstimationTaskId), occurredAt);
    }

    public void PublishProjectEstimationStarted(Quotation quotation, DateTimeOffset occurredAt) =>
        AddEstimationTaskEvent(ProjectQuotationEventNames.EstimationStarted, quotation, occurredAt);

    public void PublishProjectReturnedToEstimation(Quotation quotation, DateTimeOffset occurredAt) =>
        AddEstimationTaskEvent(ProjectQuotationEventNames.ReturnedToEstimation, quotation, occurredAt);

    // Mismo payload que sent.v1: Pipeline lo lee con el mismo lector (spec 2026-12-15 de aprobación). El total es el del documento aprobado.
    public void PublishProjectApproved(Quotation quotation, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        Add(ProjectQuotationEventNames.Approved, quotation.Id.Value, new SentPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ClientId, quotation.AdvisorId.Value,
            quotation.Total, quotation.Currency, occurredAt), occurredAt);
    }

    public void PublishProjectClientResponded(Quotation quotation, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        var response = quotation.ProjectClientResponse
            ?? throw new InvalidOperationException("Only a quotation with a client response publishes this event.");
        Add(ProjectQuotationEventNames.ClientResponded, quotation.Id.Value, new ProjectClientRespondedPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ProjectName ?? string.Empty,
            quotation.AdvisorId.Value, response.Answer.ToString(), quotation.Version, occurredAt), occurredAt);
    }

    public void PublishProjectAwaitingReply(Quotation quotation, Guid linkId, DateTimeOffset sentAt, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        Add(ProjectQuotationEventNames.AwaitingReply, quotation.Id.Value, new ProjectAwaitingReplyPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ProjectName ?? string.Empty,
            quotation.AdvisorId.Value, linkId, sentAt, occurredAt), occurredAt);
    }

    public void PublishProjectExpiring(Quotation quotation, Guid linkId, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        var validUntil = quotation.ValidUntil
            ?? throw new InvalidOperationException("Only a quotation with a validity date publishes this event.");
        Add(ProjectQuotationEventNames.Expiring, quotation.Id.Value, new ProjectExpiringPayload(
            quotation.TenantId, quotation.Id.Value, quotation.QuotationNumber, quotation.ProjectName ?? string.Empty,
            quotation.AdvisorId.Value, linkId, validUntil, occurredAt), occurredAt);
    }

    // Los dos eventos que mueven la tarea de estimación llevan lo mínimo para que Soporte la encuentre y la ordene (spec 2026-12-15 §2).
    private void AddEstimationTaskEvent(string eventName, Quotation quotation, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(quotation);
        var taskId = quotation.ProjectEstimationTaskId
            ?? throw new InvalidOperationException("Only a quotation with an estimation task publishes this event.");
        Add(eventName, quotation.Id.Value, new ProjectEstimationTaskPayload(
            quotation.TenantId, quotation.Id.Value, taskId, quotation.Version, occurredAt), occurredAt);
    }

    // Las líneas del pedido en su orden, con lo que el inventario necesita: el id de la línea, la variante, la cantidad y el tipo
    // de producto congelado (sólo las físicas mueven stock; las de servicio viajan igual y el consumidor las aparta).
    private static OrderLinePayload[] LinesOf(Order order) =>
        [.. order.Items
            .OrderBy(item => item.Position)
            .Select(item => new OrderLinePayload(item.Id.Value, item.VariantId, item.Quantity, item.Kind.ToString()))];

    // Un evento mayorista de un pedido sin vínculo no tiene a quién llegar: es un error de quien llama, no un dato.
    private static (Guid BuyerTenantId, Guid PurchaseOrderId) WholesaleLinkOf(Order order) =>
        order is { Source: OrderSource.Wholesale, BuyerTenantId: { } buyer, PurchaseOrderId: { } purchaseOrder }
            ? (buyer, purchaseOrder)
            : throw new InvalidOperationException("Only a wholesale order linked to a purchase order publishes wholesale events.");

    private void Add<TPayload>(string eventName, Guid correlationId, TPayload payload, DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new QuotationsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = eventName,
            PayloadJson = JsonSerializer.Serialize(payload),
            CorrelationId = correlationId.ToString("D", CultureInfo.InvariantCulture),
            OccurredAt = occurredAt,
        });

    // Los nombres en camelCase son el contrato: System.Text.Json serializa los records con el nombre
    // del parámetro tal cual.
    private sealed record SentPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, Guid clientId, Guid advisorMemberId,
        decimal total, string currency, DateTimeOffset occurredAt);

    private sealed record DeletedPayload(Guid tenantId, Guid quotationId, DateTimeOffset occurredAt);

    private sealed record ConvertedPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, Guid clientId, Guid advisorMemberId,
        decimal total, string currency, DateTimeOffset occurredAt, Guid orderId, string orderNumber);

    private sealed record OrderCreatedPayload(
        Guid tenantId, Guid orderId, string orderNumber, Guid clientId, Guid advisorMemberId, decimal total,
        string currency, string source, Guid? quotationId, DateTimeOffset occurredAt,
        int version, bool awaitingWholesaleApproval, IReadOnlyList<OrderLinePayload> lines);

    private sealed record OrderLinePayload(Guid lineId, Guid variantId, decimal quantity, string productKind);

    private sealed record OrderEditedPayload(
        Guid tenantId, Guid orderId, long version, DateTimeOffset occurredAt, IReadOnlyList<OrderLinePayload> lines);

    private sealed record OrderPreparedPayload(
        Guid tenantId, Guid orderId, long version, DateTimeOffset occurredAt, string origin,
        IReadOnlyList<OrderLinePayload> lines);

    private sealed record OrderStockMarkPayload(Guid tenantId, Guid orderId, long version, DateTimeOffset occurredAt);

    private sealed record OrderArchivedPayload(
        Guid tenantId, Guid orderId, long version, DateTimeOffset occurredAt, bool isPrepared,
        IReadOnlyList<OrderLinePayload> lines);

    private sealed record OrderUnarchivedPayload(
        Guid tenantId, Guid orderId, long version, DateTimeOffset occurredAt, bool isPrepared);

    private sealed record OrderCancelledPayload(
        Guid tenantId, Guid orderId, Guid? quotationId, string source, DateTimeOffset occurredAt,
        long version, bool fromPlatform);

    private sealed record OrderDeletedPayload(
        Guid tenantId, Guid orderId, Guid? quotationId, long version, DateTimeOffset occurredAt);

    private sealed record ShippingPartyChangedPayload(
        Guid tenantId, Guid orderId, string source, DateTimeOffset occurredAt);

    // Los campos de totales son los del spec 2026-12-17 rama 1 R1 y se agregan al final: los lectores los toman por nombre
    // (ContractTests los fija con su nombre exacto). Envío, excedente de IVA, retenciones con desglose y neto, ya calculados.
    private sealed record WholesaleApprovedPayload(
        Guid tenantId, Guid orderId, string orderNumber, Guid buyerTenantId, Guid purchaseOrderId, string currency,
        DateTimeOffset approvedAt, IReadOnlyList<WholesaleApprovedLinePayload> lines, long version, DateTimeOffset occurredAt,
        decimal freightSubtotal, decimal freightTaxAmount, bool vatSurplus, decimal taxAmount, decimal total,
        decimal retentionAmount, decimal netTotal, IReadOnlyList<WholesaleApprovedWithholdingPayload> withholdings,
        IReadOnlyList<WholesaleRemovedLinePayload> removedLines);

    private sealed record WholesaleApprovedLinePayload(
        Guid? sourcePurchaseOrderLineId, Guid variantId, string code, string name, decimal quantity, decimal unitPrice,
        decimal taxPercentage, Guid lineId, string productKind, string? changeReason);

    private sealed record WholesaleRemovedLinePayload(Guid sourcePurchaseOrderLineId, string? changeReason);

    // Una retención que aplicó al pedido, con la base sobre la que se calculó y su monto (spec 2026-12-17 rama 1 R1).
    private sealed record WholesaleApprovedWithholdingPayload(string name, decimal ratePercent, decimal @base, decimal amount);

    // Evento para la campanita de Notifications (spec 2026-12-15 §2): el líder y quién lo pasó, por id; el nombre y el número, para
    // que el aviso se pinte sin consultar la cotización.
    private sealed record ProjectScopeSubmittedPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, string name, Guid leadMemberId,
        Guid submittedByMemberId, long version, DateTimeOffset occurredAt, Guid? estimationTaskId);

    // Spec 792: la campanita del líder. Sin el texto del cliente, que no sale de la cotización.
    private sealed record ProjectClientRespondedPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, string name, Guid leadMemberId,
        string answer, long version, DateTimeOffset occurredAt);

    private sealed record ProjectAwaitingReplyPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, string name, Guid leadMemberId,
        Guid linkId, DateTimeOffset sentAt, DateTimeOffset occurredAt);

    private sealed record ProjectExpiringPayload(
        Guid tenantId, Guid quotationId, string quotationNumber, string name, Guid leadMemberId,
        Guid linkId, DateOnly validUntil, DateTimeOffset occurredAt);

    // Spec 2026-12-15 §2: lo que Soporte necesita para mover la tarea de estimación de la cotización.
    private sealed record ProjectEstimationTaskPayload(
        Guid tenantId, Guid quotationId, Guid estimationTaskId, long version, DateTimeOffset occurredAt);

    private sealed record WholesaleCancelledPayload(
        Guid tenantId, Guid orderId, Guid buyerTenantId, Guid purchaseOrderId, DateTimeOffset cancelledAt, bool byBuyer);
}
