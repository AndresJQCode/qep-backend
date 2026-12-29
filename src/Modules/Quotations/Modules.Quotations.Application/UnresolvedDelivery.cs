using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Un pedido de Shopify que se despacha y no trae parte de envío es uno cuya dirección no llegó, llegó incompleta o no se
/// pudo resolver: decir que es la del cliente mandaría el paquete a otro lado. La comparten el PDF y el Excel del pedido.
/// </summary>
internal static class UnresolvedDelivery
{
    public const string Text = "Dirección por confirmar";

    public static bool AppliesTo(string source, bool isStorePickup, bool hasShippingParty) =>
        source == nameof(OrderSource.Shopify) && !isStorePickup && !hasShippingParty;
}
