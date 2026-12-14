namespace Modules.Store.Domain;

/// <summary>Cómo le llega al comprador un pedido de la tienda. Viaja por nombre: el diccionario lo tiene el frontend.</summary>
public enum StoreDeliveryMethod
{
    /// <summary>Envío a domicilio: el pedido va a la dirección del comprador y cobra el precio fijo del envío.</summary>
    HomeDelivery,

    /// <summary>Recoger en tienda: el comprador recoge en un punto de recogida, sin flete.</summary>
    StorePickup,
}
