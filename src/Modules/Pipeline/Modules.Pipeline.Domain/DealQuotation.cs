namespace Modules.Pipeline.Domain;

/// <summary>
/// Spec 2026-10-13 §4.4: la foto que Pipeline guarda de cada cotización que le llegó por evento. Una cotización pertenece a lo
/// sumo a un negocio (PK <c>(tenant_id, quotation_id)</c>). Con ella el tablero muestra el número de la principal sin leer
/// Quotations. <see cref="DealQuotationStatus.Converted"/> y <see cref="DealQuotationStatus.Approved"/> (una cotización de proyecto
/// aprobada, sin pedido) no vuelven a <see cref="DealQuotationStatus.Sent"/>: un sent que llega tarde (reintento) no deshace ni la
/// conversión ni la aprobación.
/// </summary>
public sealed class DealQuotation
{
    public const int NumberMaxLength = 40;

    private DealQuotation()
    {
        QuotationNumber = string.Empty;
        Currency = string.Empty;
    }

    public Guid TenantId { get; private set; }

    public Guid QuotationId { get; private set; }

    public Guid? DealId { get; private set; }

    public Guid CustomerId { get; private set; }

    public string QuotationNumber { get; private set; }

    public decimal Total { get; private set; }

    public string Currency { get; private set; }

    public DealQuotationStatus Status { get; private set; }

    public Guid? OrderId { get; private set; }

    public DateTimeOffset? OrderCancelledAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static DealQuotation Create(
        Guid tenantId, Guid quotationId, string quotationNumber, Guid customerId, decimal total, string currency, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            QuotationId = quotationId,
            QuotationNumber = quotationNumber,
            CustomerId = customerId,
            Total = total,
            Currency = currency,
            Status = DealQuotationStatus.Sent,
            UpdatedAt = now,
        };

    public void Refresh(
        string quotationNumber, Guid customerId, decimal total, string currency, bool converted, Guid? orderId, DateTimeOffset now)
    {
        QuotationNumber = quotationNumber;
        CustomerId = customerId;
        Total = total;
        Currency = currency;
        if (converted)
        {
            Status = DealQuotationStatus.Converted;

            // Un converted repetido o desordenado (sin pedido, o del mismo pedido) no borra ni el pedido ni su anulación: sólo un
            // pedido distinto es una conversión nueva y deja sin efecto la anulación anterior.
            if (orderId is { } newOrderId && newOrderId != OrderId)
            {
                OrderId = newOrderId;
                OrderCancelledAt = null;
            }
        }

        UpdatedAt = now;
    }

    /// <summary>Spec 2026-12-15 de aprobación: el cliente aprobó la cotización de proyecto. Deja la foto en
    /// <see cref="DealQuotationStatus.Approved"/> y sin pedido (<see cref="OrderId"/> no se toca: una aprobación no es una conversión).
    /// Una foto ya <see cref="DealQuotationStatus.Converted"/> sigue siéndolo.</summary>
    /// <returns><c>true</c> sólo si la foto entra a <see cref="DealQuotationStatus.Approved"/> ahora; <c>false</c> si ya lo estaba
    /// (aprobación repetida, el mismo hecho reentregado) o es <see cref="DealQuotationStatus.Converted"/>.</returns>
    public bool MarkApproved(string quotationNumber, Guid customerId, decimal total, string currency, DateTimeOffset now)
    {
        QuotationNumber = quotationNumber;
        CustomerId = customerId;
        Total = total;
        Currency = currency;
        var entersApproved = Status != DealQuotationStatus.Converted && Status != DealQuotationStatus.Approved;
        if (Status != DealQuotationStatus.Converted)
        {
            Status = DealQuotationStatus.Approved;
        }

        UpdatedAt = now;
        return entersApproved;
    }

    public void LinkTo(Guid dealId, DateTimeOffset now)
    {
        DealId = dealId;
        UpdatedAt = now;
    }

    public void Unlink(DateTimeOffset now)
    {
        DealId = null;
        UpdatedAt = now;
    }

    /// <summary>Marca como anulado el pedido <paramref name="orderId"/>. Sin pedido conocido (el order.cancelled llegó antes que el
    /// converted) lo adopta, así el converted del mismo pedido no se toma por una conversión nueva. Si el pedido vigente es otro,
    /// el aviso es viejo y no cambia nada.</summary>
    /// <returns><c>false</c> si el aviso no es del pedido vigente y se ignoró.</returns>
    public bool MarkOrderCancelled(Guid orderId, DateTimeOffset now)
    {
        if (OrderId is { } current && current != orderId)
        {
            return false;
        }

        OrderId = orderId;
        OrderCancelledAt = now;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Tarjeta 606: el pedido <paramref name="orderId"/> se eliminó. La foto deja de apuntar a él; la cotización sigue
    /// como estaba (una convertida sigue <see cref="DealQuotationStatus.Converted"/>).</summary>
    /// <returns><c>false</c> si el pedido vigente es otro, o no hay ninguno, y nada cambió.</returns>
    public bool ClearOrder(Guid orderId, DateTimeOffset now)
    {
        if (OrderId != orderId)
        {
            return false;
        }

        OrderId = null;
        OrderCancelledAt = null;
        UpdatedAt = now;
        return true;
    }
}
