using Modules.Store.Domain;

namespace Modules.Store.Application;

// Las formas del contrato público. Son records propios y a propósito más chicos que los del backoffice: nunca viajan costos, pisos,
// la escala global, ids de cuentas de cobro, el código ni el código de barras de una variante, ni el id del tenant.

/// <summary>El formato regional del tenant, el mismo de <c>/auth/me</c>.</summary>
public sealed record PublicRegionalFormatDto(
    string TimeZone, string DateFormat, string NumberFormat, string DefaultCurrency, string Country);

/// <summary>
/// El banner de la tienda con la URL de cada versión (spec 2026-12-05). Si falta la de un dispositivo, ahí no se muestra imagen: el
/// storefront elige por el tamaño de pantalla sin conocer las reglas de Storage (BFF). Las dos claves viajan siempre, en null si no hay.
/// </summary>
public sealed record PublicBannerDto(string? Text, string? DesktopImageUrl, string? MobileImageUrl);

/// <summary>
/// El icono de la app (PWA), con las tres variantes ya resueltas: el manifest pide 192×192 y 512×512 (Chrome/Android) y Safari/iOS usa
/// un <c>apple-touch-icon</c> de 180×180. Viajan como URL para que el storefront no tenga que conocer la convención de variantes de
/// Storage (BFF). Cuando viaja, las tres vienen siempre y cada una es un PNG cuadrado de exactamente ese lado.
/// </summary>
public sealed record PublicStoreIconDto(string Url192, string Url512, string Url180);

/// <summary>
/// El contacto como lo pinta la tienda: el del backoffice más el enlace <c>wa.me</c> ya armado, para que el storefront no tenga que
/// saber limpiar un número. Va siempre, null sin número: el storefront lo lee como obligatorio y anulable.
/// </summary>
/// <param name="WhatsAppUrl"><c>https://wa.me/</c> más sólo los dígitos del número (el formato que exige wa.me, sin «+» ni espacios).</param>
public sealed record PublicStoreContactDto(
    string? WhatsApp,
    string? WhatsAppUrl,
    string? Address,
    string? Schedule,
    string? InstagramUrl,
    string? FacebookUrl,
    string? TiktokUrl)
{
    public static PublicStoreContactDto From(StoreContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return new PublicStoreContactDto(
            contact.WhatsApp,
            WhatsAppUrlOf(contact.WhatsApp),
            contact.Address,
            contact.Schedule,
            contact.InstagramUrl,
            contact.FacebookUrl,
            contact.TiktokUrl);
    }

    private static string? WhatsAppUrlOf(string? whatsApp)
    {
        var digits = new string((whatsApp ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        return digits.Length == 0 ? null : $"https://wa.me/{digits}";
    }
}

/// <summary>El precio fijo del envío a domicilio en una moneda, IVA incluido; 0 es envío gratis.</summary>
public sealed record PublicShippingPriceDto(string Currency, decimal Price);

public sealed record PublicHomeDeliveryDto(IReadOnlyList<PublicShippingPriceDto> Prices);

/// <summary>Un punto de recogida como lo pinta el checkout: sin país ni ids de ciudad, que no usa (BFF).</summary>
public sealed record PublicPickupPointDto(Guid Id, string Name, string Address, string CityName, string Schedule);

/// <param name="Points">Sólo los activos, en el orden guardado (BFF).</param>
public sealed record PublicStorePickupDto(IReadOnlyList<PublicPickupPointDto> Points);

/// <param name="Colors">Sólo los colores ya resueltos; los contrastes y los overrides son del backoffice.</param>
/// <param name="Currencies">Los códigos en el orden guardado; la principal se informa aparte y la tienda decide cuál muestra primero.</param>
/// <param name="ShowPrices">Sólo visual: los montos siguen viajando en /products, /products/{id}, /cart/quote, el recibo y buyer/orders.</param>
/// <param name="FeaturedCategories">Las destacadas que tienen productos en alguna de las monedas de la tienda; la app las cruza con la moneda elegida.</param>
/// <param name="Icon">
/// El icono para instalar la tienda como app, con sus tres tamaños ya resueltos (manifest y <c>apple-touch-icon</c>, BFF). null es «sin
/// icono»: no hay, o el guardado ya no es un icono publicado con sus tres variantes.
/// </param>
/// <param name="PaymentMethods">
/// Sólo los métodos prendidos, por nombre (<c>CashOnDelivery</c>, <c>Transfer</c>, <c>PayInStore</c>): el checkout pinta las opciones que puede ofrecer sin
/// conocer los que el tenant apagó (BFF).
/// </param>
/// <param name="HomeDelivery">
/// Los precios del envío de todas las monedas, en el orden guardado: el checkout pinta el de la moneda elegida sin otra llamada (BFF).
/// null con el envío a domicilio apagado.
/// </param>
/// <param name="StorePickup">Los puntos donde se puede recoger; null con recoger en tienda apagado.</param>
/// <param name="CheckoutFields">Qué exige el checkout; viaja siempre (BFF).</param>
public sealed record PublicStoreDto(
    string Name,
    string? LogoUrl,
    StoreColorsDto? Colors,
    PublicBannerDto Banner,
    PublicStoreIconDto? Icon,
    PublicStoreContactDto Contact,
    string? DataPolicyUrl,
    string PricingMode,
    bool ShowPrices,
    IReadOnlyList<string> Currencies,
    string? PrimaryCurrency,
    IReadOnlyList<string> SalesCountries,
    IReadOnlyList<StoreFeaturedCategoryDto> FeaturedCategories,
    PublicRegionalFormatDto RegionalFormat,
    IReadOnlyList<string> PaymentMethods,
    PublicHomeDeliveryDto? HomeDelivery,
    PublicStorePickupDto? StorePickup,
    StoreCheckoutFieldsDto CheckoutFields);

/// <summary>La cuenta a la que el comprador transfiere. <c>HolderName</c> es la empresa dueña de la cuenta (vacío si ya no existe) y
/// <c>Amount</c> el total del pedido: viaja todo junto para que la confirmación no arme nada (BFF).</summary>
public sealed record PublicTransferDto(string BankName, string AccountNumber, string HolderName, decimal Amount, string Currency);

/// <param name="ProductCount">Acumulado: los productos de la categoría y los de todas sus descendientes, en la moneda pedida.</param>
public sealed record PublicCategoryDto(Guid Id, string Name, Guid? ParentId, int ProductCount);

public sealed record PublicCategoriesDto(string Currency, IReadOnlyList<PublicCategoryDto> Items);

/// <param name="PriceFrom">El precio de lista más bajo entre las variantes vendibles en la moneda, IVA incluido.</param>
/// <param name="VariantId">
/// La única variante vendible en la moneda cuando <paramref name="HasVariants"/> es falso; null cuando es verdadero. Existe para el botón
/// «Agregar al carrito» de la grilla del storefront: sin él tendría que pedir la ficha en cada clic para saber qué variante agregar
/// (spec 2026-11-05 tienda-publica-variant-id-en-listado). Viaja siempre, también en null.
/// </param>
public sealed record PublicProductCardDto(
    Guid Id, string Name, Guid? CategoryId, string? ImageUrl, decimal PriceFrom, decimal PriceTo, bool HasVariants, Guid? VariantId);

public sealed record PublicProductsPageDto(
    string Currency, IReadOnlyList<PublicProductCardDto> Items, int Total, int Page, int PageSize);

/// <param name="Final">El precio por unidad con este descuento, derivado en el servidor.</param>
public sealed record PublicScaleDto(
    int FromUnit, int ToUnit, decimal Discount, decimal Final, string Restriction, int? Multiple, bool AllowGrouping);

/// <param name="Scales">Vacías en una tienda «sólo detal».</param>
/// <param name="OptionValueIds">Los ids de <see cref="PublicOptionValueDto"/> que arman la variante; vacía en un producto sin opciones.</param>
public sealed record PublicVariantDto(
    Guid Id,
    string Name,
    IReadOnlyList<Guid> OptionValueIds,
    string? ImageUrl,
    decimal Price,
    IReadOnlyList<int> PackagingUnits,
    IReadOnlyList<PublicScaleDto> Scales);

/// <param name="Images">La galería en orden; la primera es la principal.</param>
/// <param name="Options">Las opciones con los valores que alguna variante vendible usa: el selector de la ficha.</param>
public sealed record PublicProductDto(
    Guid Id,
    string Name,
    string? Description,
    Guid? CategoryId,
    string? ImageUrl,
    IReadOnlyList<string> Images,
    IReadOnlyList<PublicOptionDto> Options,
    string Currency,
    IReadOnlyList<PublicVariantDto> Variants);

public sealed record PublicOptionDto(string Name, IReadOnlyList<PublicOptionValueDto> Values);

public sealed record PublicOptionValueDto(Guid Id, string Name);

public sealed record PublicGeoItemDto(Guid Id, string Name);

public sealed record PublicGeoListDto(IReadOnlyList<PublicGeoItemDto> Items);

/// <summary>El cuerpo de <c>POST /cart/quote</c>. Todo anulable en el binding: un campo ausente es un 422 y no un 400 del deserializador.</summary>
/// <param name="DeliveryMethod">Un nombre de <see cref="StoreDeliveryMethod"/>; ausente es <c>HomeDelivery</c>.</param>
public sealed record PublicCartRequest(
    string? Currency, IReadOnlyList<PublicCartLineRequest?>? Lines, string? DeliveryMethod = null);

public sealed record PublicCartLineRequest(Guid VariantId, int Quantity);

public sealed record PublicCartQuoteLineDto(
    Guid VariantId,
    Guid ProductId,
    string Name,
    string? ImageUrl,
    int Quantity,
    decimal UnitPrice,
    decimal DiscountPercentage,
    bool ScaleApplied,
    decimal DiscountedUnitPrice,
    decimal LineTotal);

/// <param name="Unavailable">Las variantes del carrito que la tienda ya no vende en esa moneda. Se reportan y no se cobran.</param>
/// <param name="ShippingAmount">El envío, para que el resumen lo muestre aparte; <c>Total</c> ya lo incluye.</param>
public sealed record PublicCartQuoteDto(
    string Currency,
    IReadOnlyList<PublicCartQuoteLineDto> Lines,
    IReadOnlyList<PublicUnavailableLineDto> Unavailable,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal TaxAmount,
    decimal ShippingAmount,
    decimal Total);

/// <param name="Reason">Hoy siempre <see cref="NotAvailable"/>; es texto para que un motivo nuevo no rompa al storefront.</param>
/// <param name="Name">El nombre con que la cotización llama a esa variante, para decirle al comprador cuál línea quedó fuera; null sólo si la
/// variante ya no existe (borrada) o es de otro tenant. No lleva precio ni existencias.</param>
public sealed record PublicUnavailableLineDto(Guid VariantId, string Reason, string? Name)
{
    public const string NotAvailable = "NotAvailable";

    public static PublicUnavailableLineDto Of(Guid variantId, string? name) => new(variantId, NotAvailable, name);
}
