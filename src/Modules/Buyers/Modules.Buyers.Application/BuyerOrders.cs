using BuildingBlocks.Application;
using FluentValidation;

namespace Modules.Buyers.Application;

/// <summary><c>ImageUrl</c>: la foto actual del catálogo, null si no hay (spec 2026-11-15).</summary>
public sealed record BuyerOrderLineDto(
    string Name, decimal Quantity, decimal UnitPrice, decimal LineTotal, string? ImageUrl);

/// <summary>Contrato con <c>qep-storefront</c>. Los cuatro ejes del pedido viajan por nombre (spec 2026-11-10 §9):
/// <c>Status</c> (<c>Open</c> | <c>Archived</c> | <c>Cancelled</c>), <c>PaymentStatus</c>, <c>FulfillmentStatus</c>
/// (<c>NotPrepared</c> | <c>Prepared</c>) e <c>Invoiced</c>. <c>IsStorePickup</c> es el mismo valor del detalle y va también
/// en la lista (owner, 2026-11-11) porque la tienda muestra «Listo para recoger» o «Enviado» para un pedido preparado
/// directamente en la lista: sin él tendría que pedir el detalle de cada pedido.</summary>
public sealed record BuyerOrderSummaryDto(
    Guid Id, string Number, DateTimeOffset CreatedAt, string Status, string PaymentStatus,
    string FulfillmentStatus, bool Invoiced,
    decimal Total, string Currency, int LineCount, string FirstLineName, bool CanCancel, bool IsStorePickup);

public sealed record BuyerOrderBillingDto(
    string Name, string? IdentificationType, string? IdentificationNumber, string? Email, string? Phone,
    string? Address, string Country, string? DepartmentName, string? CityName);

public sealed record BuyerOrderShippingDto(
    string? Name, string? Phone, string? Address, string Country, string? DepartmentName, string? CityName);

/// <summary>El punto de recogida como quedó guardado en el pedido (spec 2026-12-13). BFF: con la ciudad ya escrita, la tienda lo
/// pinta sin consultar los puntos actuales, que pueden haber cambiado.</summary>
public sealed record BuyerOrderPickupPointDto(string Name, string Address, string CityName, string Schedule);

/// <summary>
/// El detalle que el storefront reenvía tal cual al comprador (regla BFF: este contrato es el de la red). Se cumple
/// <c>subtotal + taxAmount + freightTotal == total</c>; no hay fila de descuento porque <c>subtotal</c> ya lo incluye (D8).
/// Con excedente de IVA las líneas van sin IVA para que sumen (D5). <c>billing</c> es <c>null</c> salvo cuando
/// <c>billedTo == "BillingParty"</c> (D7). <c>buyerNotes</c> es la nota del checkout, nunca la del asesor (D9). El backend manda los
/// montos aunque la tienda los oculte: los quita el servidor del storefront (D6). <c>paymentMethodLabel</c> es el método de pago ya
/// escrito («Contra entrega», «Transferencia» o el medio que puso el asesor; <c>null</c> sin ninguno): el storefront lo pinta sin
/// conocer el enum. <c>pickupPoint</c> es la copia del punto de un pedido que se recoge; <c>null</c> en uno que se envía.
/// </summary>
public sealed record BuyerOrderDetailDto(
    Guid Id, string Number, DateTimeOffset CreatedAt, string Status, string PaymentStatus,
    string FulfillmentStatus, bool Invoiced,
    decimal Total, string Currency, int LineCount, string FirstLineName,
    IReadOnlyList<BuyerOrderLineDto> Lines, DateTimeOffset? CancelledAt, bool CanCancel,
    decimal Subtotal, decimal TaxAmount, decimal FreightTotal, bool IsStorePickup, string? CarrierName,
    string BilledTo, BuyerOrderBillingDto? Billing, BuyerOrderShippingDto? Shipping, string? BuyerNotes, string? PaymentMethodLabel = null,
    BuyerOrderPickupPointDto? PickupPoint = null);

public sealed record BuyerOrderPageDto(IReadOnlyList<BuyerOrderSummaryDto> Items, int Page, int PageSize, int Total);

/// <summary>Buyers → Quotations, sin verlo: el adaptador vive en Bootstrapper. <c>null</c> = no existe para ese comprador en ese tenant.</summary>
public interface IBuyerOrders
{
    Task<BuyerOrderPageDto> ListAsync(Guid tenantId, Guid accountId, int page, int pageSize, CancellationToken cancellationToken);

    Task<BuyerOrderDetailDto?> FindAsync(Guid tenantId, Guid accountId, Guid orderId, CancellationToken cancellationToken);

    Task<BuyerOrderDetailDto?> CancelAsync(Guid tenantId, Guid accountId, Guid orderId, CancellationToken cancellationToken);
}

public sealed record ListBuyerOrdersQuery(string Host, string? Token, int Page, int PageSize) : IQuery<BuyerOrderPageDto>;

public sealed class ListBuyerOrdersQueryValidator : AbstractValidator<ListBuyerOrdersQuery>
{
    public const int MaxPageSize = 50;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se rechaza: sin el tope el producto se desborda.</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;

    public ListBuyerOrdersQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize);
    }
}

public sealed record GetBuyerOrderQuery(string Host, string? Token, Guid OrderId) : IQuery<BuyerOrderDetailDto>;

public sealed record CancelBuyerOrderCommand(string Host, string? Token, Guid OrderId) : ICommand<BuyerOrderDetailDto>;

internal static class BuyerOrderErrors
{
    public static ResourceNotFoundException NotFound() => new("order.order.not_found", "The order was not found.");
}

/// <summary>Orden: host (404) → paginación (422) → sesión (401) → pedidos del comprador de la sesión en el tenant de la tienda.</summary>
public sealed class ListBuyerOrdersHandler(
    IBuyerStorefronts storefronts, BuyerSessions sessions, IBuyerOrders orders, IValidator<ListBuyerOrdersQuery> validator)
    : IQueryHandler<ListBuyerOrdersQuery, BuyerOrderPageDto>
{
    public async Task<BuyerOrderPageDto> HandleAsync(ListBuyerOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var storefront = await storefronts.ResolveAsync(query.Host, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        var session = await sessions.RequireAsync(storefront.Host, query.Token, cancellationToken);
        return await orders.ListAsync(storefront.TenantId, session.AccountId, query.Page, query.PageSize, cancellationToken);
    }
}

public sealed class GetBuyerOrderHandler(IBuyerStorefronts storefronts, BuyerSessions sessions, IBuyerOrders orders)
    : IQueryHandler<GetBuyerOrderQuery, BuyerOrderDetailDto>
{
    public async Task<BuyerOrderDetailDto> HandleAsync(GetBuyerOrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var storefront = await storefronts.ResolveAsync(query.Host, cancellationToken);
        var session = await sessions.RequireAsync(storefront.Host, query.Token, cancellationToken);
        return await orders.FindAsync(storefront.TenantId, session.AccountId, query.OrderId, cancellationToken)
            ?? throw BuyerOrderErrors.NotFound();
    }
}

public sealed class CancelBuyerOrderHandler(IBuyerStorefronts storefronts, BuyerSessions sessions, IBuyerOrders orders)
    : ICommandHandler<CancelBuyerOrderCommand, BuyerOrderDetailDto>
{
    public async Task<BuyerOrderDetailDto> HandleAsync(CancelBuyerOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var storefront = await storefronts.ResolveAsync(command.Host, cancellationToken);
        var session = await sessions.RequireAsync(storefront.Host, command.Token, cancellationToken);
        return await orders.CancelAsync(storefront.TenantId, session.AccountId, command.OrderId, cancellationToken)
            ?? throw BuyerOrderErrors.NotFound();
    }
}
