namespace Modules.Store.Domain;

/// <summary>
/// Los campos del <c>PUT /store/settings</c>, ya con la forma validada por FluentValidation en
/// Application. Los colores viajan como texto: que sean <c>#RRGGBB</c> lo decide el dominio.
/// </summary>
public sealed record StoreSettingsInput(
    string? Slug,
    string? Name,
    string? PrimaryColor,
    string? OnPrimaryColor,
    string? AccentTextColor,
    Guid? DesktopBannerFileId,
    Guid? MobileBannerFileId,
    string? BannerText,
    Guid? IconFileId,
    StoreContact Contact,
    string? DataPolicyUrl,
    StorePricingMode PricingMode,
    IReadOnlyList<StoreCurrency> Currencies,
    string? PrimaryCurrency,
    IReadOnlyList<string> SalesCountries,
    IReadOnlyList<Guid> FeaturedCategoryIds,
    Guid? AdvisorMembershipId,
    bool ShowPrices,
    // Null = conservar los métodos guardados (como el campo ausente del PUT).
    StorePaymentMethods? PaymentMethods = null,
    // Null = conservar lo guardado, como PaymentMethods.
    StoreDeliveryMethods? DeliveryMethods = null,
    IReadOnlyList<StorePickupPoint>? PickupPoints = null,
    // Null = conservar lo guardado, como PaymentMethods.
    StoreCheckoutFields? CheckoutFields = null);
