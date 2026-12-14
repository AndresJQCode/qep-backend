namespace Modules.Store.Domain;

/// <summary>Cómo paga el comprador un pedido de la tienda. Viaja por nombre: el diccionario lo tiene el frontend.</summary>
public enum StorePaymentMethod
{
    /// <summary>Contra entrega: se paga al recibir; sólo con envío a domicilio.</summary>
    CashOnDelivery,

    /// <summary>Transferencia: el comprador paga a la cuenta de la moneda del pedido.</summary>
    Transfer,

    /// <summary>Pago en tienda: se paga al recoger; sólo con recoger en tienda.</summary>
    PayInStore,
}
