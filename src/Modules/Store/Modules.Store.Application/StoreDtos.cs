using System.Text.Json.Serialization;
using Modules.Store.Domain;

namespace Modules.Store.Application;

// Las formas de HTTP contract A. Todo lo que llega es anulable en el binding para que un campo ausente sea un 422 de
// validation.failed con su campo y no un 400 del deserializador; las enumeraciones viajan por nombre, como texto.

/// <summary>El cuerpo plano de <c>PUT /store/settings</c>.</summary>
public sealed record StoreSettingsRequest(
    string? Slug,
    string? Name,
    string? PrimaryColor,
    string? OnPrimaryColor,
    string? AccentTextColor,
    // Spec 2026-12-05: cada versión del banner es opcional; null o ausente = sin imagen en esa versión. Sin campo de transición: un
    // cuerpo viejo con bannerFileId se lee como «sin imágenes» (aceptado por el owner, sólo había un tenant con banner).
    Guid? DesktopBannerFileId,
    Guid? MobileBannerFileId,
    string? BannerText,
    string? WhatsApp,
    string? Address,
    string? Schedule,
    string? InstagramUrl,
    string? FacebookUrl,
    string? TiktokUrl,
    string? DataPolicyUrl,
    string? PricingMode,
    IReadOnlyList<StoreCurrencyRequest?>? Currencies,
    string? PrimaryCurrency,
    IReadOnlyList<string?>? SalesCountries,
    IReadOnlyList<Guid>? FeaturedCategoryIds,
    Guid? AdvisorMembershipId,
    // Ausente o null conserva el valor guardado, a propósito fuera de la regla de arriba: un frontend en producción durante
    // el despliegue no conoce el campo, y un 422 trabaría cada guardado o un null leído como false apagaría los precios.
    bool? ShowPrices,
    // Spec 2026-12-05: el icono de la app. Ausente tampoco es 422, por la misma razón (el backoffice desplegado no conoce el campo), pero
    // a diferencia de ShowPrices ausente NO conserva: null o ausente es «sin icono», que es lo que fija el contrato. Guardar desde el
    // backoffice viejo deja la tienda sin icono, consecuencia aceptada (de todas formas no tiene cómo ponerlo).
    Guid? IconFileId,
    // Ausente o null conserva lo guardado, como ShowPrices: el backoffice desplegado no conoce el campo, y un 422 (o un null leído
    // como «todo apagado») trabaría cada guardado.
    StorePaymentMethodsRequest? PaymentMethods = null,
    // Ausente o null conserva lo guardado, como PaymentMethods: el backoffice desplegado no conoce estos dos campos (BFF).
    StoreDeliveryMethodsRequest? DeliveryMethods = null,
    // Si viene, reemplaza la lista entera: id null es un punto nuevo y un id que no viene se borra.
    IReadOnlyList<StorePickupPointRequest?>? PickupPoints = null,
    // Ausente o null conserva lo guardado, como PaymentMethods: el backoffice desplegado no conoce el campo (BFF).
    StoreCheckoutFieldsRequest? CheckoutFields = null);

/// <param name="EmailRequired">
/// Ausente o null conserva lo guardado: cada campo del checkout se cambia sin tener que mandar los demás.
/// </param>
/// <param name="DocumentRequired">Si el documento (tipo y número) es obligatorio; ausente o null conserva lo guardado.</param>
public sealed record StoreCheckoutFieldsRequest(bool? EmailRequired, bool? DocumentRequired = null);

/// <summary>Contra entrega y transferencia viajan juntas: presente el objeto, a ninguna se le adivina el valor.</summary>
/// <param name="PayInStore">
/// Ausente o null conserva lo guardado, a diferencia de los otros dos: el backoffice desplegado manda el objeto sin este campo (BFF).
/// </param>
public sealed record StorePaymentMethodsRequest(bool? CashOnDelivery, bool? Transfer, bool? PayInStore = null);

/// <summary>Los dos métodos de envío viajan juntos: presente el objeto, a ninguno se le adivina el valor.</summary>
public sealed record StoreDeliveryMethodsRequest(bool? HomeDelivery, bool? StorePickup);

/// <summary>Un punto de recogida del <c>PUT</c>. En Colombia lleva los ids de DIVIPOLA; fuera, la ciudad escrita.</summary>
public sealed record StorePickupPointRequest(
    Guid? Id,
    string? Name,
    string? Address,
    string? Country,
    Guid? DepartmentId,
    Guid? CityId,
    string? CityName,
    string? Schedule,
    bool? IsActive);

/// <param name="ShippingPrice">
/// El precio fijo del envío en esta moneda (0 = gratis). Ausente o null conserva lo guardado, como <c>showPrices</c>: el backoffice
/// desplegado no conoce el campo (BFF).
/// </param>
public sealed record StoreCurrencyRequest(
    string? Currency, StoreBillingAccountRequest? BillingAccount, decimal? ShippingPrice = null);

public sealed record StoreBillingAccountRequest(Guid? CompanyId, string? BankName, string? AccountNumber, string? Currency);

/// <summary>El cuerpo de <c>POST /store/settings/colors/preview</c>.</summary>
public sealed record StoreColorPreviewRequest(string? PrimaryColor, string? OnPrimaryColor, string? AccentTextColor);

public sealed record StoreSettingsDto(
    string? Slug,
    string? StoreUrl,
    bool IsPublished,
    DateTimeOffset? PublishedAt,
    string? Name,
    string EffectiveName,
    string? LogoUrl,
    string? PrimaryColor,
    string? OnPrimaryColor,
    string? AccentTextColor,
    StoreColorsDto? ResolvedColors,
    StoreColorChecksDto? ColorChecks,
    StoreBannerDto Banner,
    // Viaja siempre, como el banner: la pantalla pinta la vista previa desde ImageUrl sin preguntar si hay icono.
    StoreIconDto Icon,
    StoreContactDto Contact,
    string? DataPolicyUrl,
    DateTimeOffset? DataPolicySetAt,
    IReadOnlyList<StoreCurrencyDto> Currencies,
    string? PrimaryCurrency,
    string PricingMode,
    bool ShowPrices,
    // Viaja siempre, incluso en false (BFF): la pantalla pinta los interruptores sin conocer el valor inicial de una tienda.
    StorePaymentMethodsDto PaymentMethods,
    // Los dos viajan siempre (BFF), como los métodos de pago.
    StoreDeliveryMethodsDto DeliveryMethods,
    // Todos los puntos, activos e inactivos, en el orden guardado: la pantalla repinta la lista entera (BFF).
    IReadOnlyList<StorePickupPointDto> PickupPoints,
    // Viaja siempre, incluso en true (BFF): el formulario pinta el interruptor sin conocer el valor inicial de una tienda.
    StoreCheckoutFieldsDto CheckoutFields,
    // Si el tenant tiene una tasa activa de IVA del flete: la pantalla pinta el aviso sin consultar Quotations (BFF).
    bool FreightTaxRateConfigured,
    IReadOnlyList<string> SalesCountries,
    IReadOnlyList<StoreFeaturedCategoryDto> FeaturedCategories,
    Guid? AdvisorMembershipId,
    // El nombre viaja con el id porque la pantalla de ajustes lo pinta sin consultar membresías (BFF).
    string? AdvisorName,
    IReadOnlyList<string> PublishBlockers,
    long Version,
    DateTimeOffset? UpdatedAt);

public sealed record StorePaymentMethodsDto(bool CashOnDelivery, bool Transfer, bool PayInStore = false);

public sealed record StoreDeliveryMethodsDto(bool HomeDelivery, bool StorePickup);

/// <summary>
/// Qué exige el checkout. Viaja siempre, en los ajustes y en la tienda pública (BFF): el formulario pinta los interruptores y
/// el checkout decide si marca el correo y el documento como obligatorios sin conocer el valor inicial de una tienda.
/// </summary>
public sealed record StoreCheckoutFieldsDto(bool EmailRequired, bool DocumentRequired);

/// <param name="DepartmentName">Resuelto junto con <paramref name="CityName"/> para pintar el punto sin consultar la geografía (BFF);
/// null fuera de Colombia.</param>
public sealed record StorePickupPointDto(
    Guid Id,
    string Name,
    string Address,
    string Country,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? CityId,
    string CityName,
    string Schedule,
    bool IsActive);

public sealed record StoreColorsDto(string Primary, string OnPrimary, string AccentText);

// Contrato A: los nombres del cable son los que ya lee el backoffice; los del dominio se quedan.
public sealed record StoreColorChecksDto(
    [property: JsonPropertyName("onPrimaryOnPrimary")] double OnPrimaryContrast,
    [property: JsonPropertyName("accentTextOnWhite")] double AccentTextContrast,
    [property: JsonPropertyName("onPrimaryLowContrast")] bool OnPrimaryLowContrast,
    [property: JsonPropertyName("accentTextLowContrast")] bool AccentTextLowContrast);

public sealed record StoreColorPreviewDto(StoreColorsDto ResolvedColors, StoreColorChecksDto ColorChecks);

/// <summary>
/// El banner con sus dos versiones (spec 2026-12-05). <paramref name="Desktop"/> y <paramref name="Mobile"/> viajan siempre, aunque vayan
/// con los dos campos en null (BFF: colección de tamaño fijo): la pantalla de «Marca y colores» pinta las dos casillas sin adivinar cuál
/// falta ni distinguir «ausente» de «vacía».
/// </summary>
public sealed record StoreBannerDto(string? Text, StoreBannerImageDto Desktop, StoreBannerImageDto Mobile);

/// <param name="ImageFileId">Lo guardado.</param>
/// <param name="ImageUrl">La URL pública de la imagen, o null si no hay o si el archivo guardado dejó de ser una imagen pública válida de
/// su dueño (Store para escritorio, StoreMobileBanner para celular).</param>
public sealed record StoreBannerImageDto(Guid? ImageFileId, string? ImageUrl);

/// <param name="ImageFileId">Lo guardado.</param>
/// <param name="ImageUrl">La URL pública del icono procesado (el original, no una variante), o null si no hay icono o si el archivo
/// guardado dejó de ser un icono publicado, igual que el banner.</param>
public sealed record StoreIconDto(Guid? ImageFileId, string? ImageUrl);

public sealed record StoreContactDto(
    string? WhatsApp,
    string? Address,
    string? Schedule,
    string? InstagramUrl,
    string? FacebookUrl,
    string? TiktokUrl);

public sealed record StoreCurrencyDto(string Currency, StoreBillingAccountDto BillingAccount, decimal ShippingPrice);

/// <summary>Banco y número en null es una empresa sin cuenta (spec 2026-11-17 §4.3).</summary>
public sealed record StoreBillingAccountDto(Guid CompanyId, string? BankName, string? AccountNumber, string Currency);

public sealed record StoreFeaturedCategoryDto(Guid Id, string Name);

public sealed record StoreBillingAccountListDto(IReadOnlyList<StoreBillingAccountOption> Items);

/// <summary>
/// Una sola traducción de los colores resueltos a su forma HTTP, para que lo que el backoffice previsualiza y lo que guarda sean
/// idénticos: los dos salen de <see cref="StoreColorScheme.Resolve"/> y de acá.
/// </summary>
internal static class StoreColorMapping
{
    public static StoreColorsDto ToDto(StoreResolvedColors colors) =>
        new(colors.Primary.ToHex(), colors.OnPrimary.ToHex(), colors.AccentText.ToHex());

    public static StoreColorChecksDto ToDto(StoreColorChecks checks) =>
        new(checks.OnPrimaryContrast, checks.AccentTextContrast, checks.OnPrimaryLowContrast, checks.AccentTextLowContrast);

    public static StoreColorPreviewDto ToPreview(StoreResolvedColors colors) =>
        new(ToDto(colors), ToDto(colors.Checks));
}
