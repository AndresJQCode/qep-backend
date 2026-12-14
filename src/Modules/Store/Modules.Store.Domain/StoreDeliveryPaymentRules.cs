namespace Modules.Store.Domain;

/// <summary>Qué método de pago admite cada método de envío. La usan los ajustes y el checkout: la regla vive sólo acá.</summary>
public static class StoreDeliveryPaymentRules
{
    public static bool Allows(StoreDeliveryMethod delivery, StorePaymentMethod payment) => delivery switch
    {
        StoreDeliveryMethod.HomeDelivery => payment is StorePaymentMethod.CashOnDelivery or StorePaymentMethod.Transfer,
        StoreDeliveryMethod.StorePickup => payment is StorePaymentMethod.PayInStore or StorePaymentMethod.Transfer,
        _ => false,
    };
}
