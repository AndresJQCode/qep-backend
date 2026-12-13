namespace Modules.Store.Domain;

/// <summary>La traducción entre el método de pago de la tienda y los datos de pago del pedido, en los dos sentidos.</summary>
public static class StoreOrderPaymentTerms
{
    /// <summary>El medio de pago que queda escrito en el pedido de una transferencia.</summary>
    public const string TransferOrderPaymentMethod = "Transferencia";

    public static (bool CashOnDelivery, string? PaymentMethod) For(StorePaymentMethod method) => method switch
    {
        StorePaymentMethod.CashOnDelivery => (true, null),
        StorePaymentMethod.Transfer => (false, TransferOrderPaymentMethod),
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown store payment method."),
    };

    /// <summary>El método de la tienda que corresponde a un pedido ya guardado; <c>false</c> si ninguno lo describe (un pedido
    /// anterior a los métodos de pago o que el asesor cambió). La contra entrega gana sobre el texto del medio.</summary>
    public static bool TryRecognize(bool cashOnDelivery, string? paymentMethod, out StorePaymentMethod method)
    {
        var isTransfer = !cashOnDelivery && paymentMethod == TransferOrderPaymentMethod;
        // Sin transferencia queda CashOnDelivery, que es también el default del enum: lo que se devuelve cuando no se reconoce.
        method = isTransfer ? StorePaymentMethod.Transfer : StorePaymentMethod.CashOnDelivery;
        return cashOnDelivery || isTransfer;
    }
}
