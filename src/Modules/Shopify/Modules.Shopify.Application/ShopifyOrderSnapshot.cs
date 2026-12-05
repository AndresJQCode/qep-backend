using System.Text.Json.Serialization;
using Modules.Shopify.Domain;

namespace Modules.Shopify.Application;

/// <summary>
/// Spec 2026-10-15 §5.2, §5.3 y §6.2: el pedido de Shopify ya normalizado, igual venga del webhook (REST) o de la conciliación
/// (GraphQL). Los montos están en la moneda de la tienda (<c>shop_money</c>/<c>shopMoney</c>), no en la del comprador. Los
/// enums de Shopify viajan en minúsculas con guion bajo, como los da REST (<c>paid</c>, <c>partially_paid</c>, <c>customer</c>).
/// <see cref="FinancialStatus"/> vacío significa que Shopify no lo mandó.
/// <para><see cref="BillingAddress"/> es la dirección de facturación (spec 2026-11-14): de ella sale la ruta de documento
/// <c>billing_address.company</c>. Tiene default para que los payloads guardados antes sigan deserializando.</para>
/// <para>El parser sólo garantiza forma: <see cref="OrderId"/>, <see cref="Name"/>, <see cref="CreatedAt"/>,
/// <see cref="UpdatedAt"/>, <see cref="Currency"/> y <see cref="TotalPrice"/> presentes y bien tipados. Los anchos (nombre,
/// estado, moneda) los valida el dominio al recibir <see cref="ToHeader"/>; el parser no recorta nada.</para>
/// </summary>
public sealed record ShopifyOrderSnapshot(
    long OrderId,
    string Name,
    long? CustomerId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    string FinancialStatus,
    string Currency,
    decimal TotalPrice,
    bool TaxesIncluded,
    bool Test,
    string? Note,
    IReadOnlyList<string> PaymentGateways,
    ShopifyBuyer Buyer,
    ShopifyAddress? ShippingAddress,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<ShopifyLine> Lines,
    IReadOnlyList<ShopifyShippingLine> ShippingLines,
    ShopifyAddress? BillingAddress = null)
{
    /// <summary>Spec 2026-12-05 §3.2: la IP del navegador del comprador tal como la trae Shopify (REST <c>browser_ip</c> o
    /// <c>client_details.browser_ip</c>; GraphQL <c>clientIp</c>), sin normalizar: eso lo hace el pedido de Quotations, que deja en
    /// <c>null</c> lo que no es IP. Viaja del parser al importador <b>en memoria</b> y no entra al payload del espejo
    /// (<see cref="JsonIgnoreAttribute"/>): la IP vive sólo en <c>quotations.orders.browser_ip</c>, que es lo que cubren la purga de
    /// 180 días y <c>customers/redact</c>, y no entra en las comparaciones de payload. Es propiedad y no parámetro posicional para
    /// que leer un payload (que no la trae) no exija el parámetro del constructor. Un snapshot releído del espejo sale sin IP.</summary>
    [JsonIgnore]
    public string? BrowserIp { get; init; }

    /// <summary>El único lugar donde el snapshot se vuelve la cabecera del espejo (§5.4). No valida: si un valor no cabe,
    /// <c>ShopifyOrderMirror.Create</c>/<c>ApplySnapshot</c> lanza <see cref="ArgumentException"/>, que es el fallo
    /// permanente.</summary>
    public ShopifyOrderHeader ToHeader() => new(
        Name,
        CustomerId,
        CreatedAt,
        CancelledAt,
        FinancialStatus.Length == 0 ? null : FinancialStatus,
        Currency,
        TotalPrice,
        TaxesIncluded);
}

/// <summary>Una línea del pedido. <see cref="Sku"/> nulo cuando Shopify no lo trae o viene vacío (el importador responde
/// <c>product_unmatched</c>); <see cref="DiscountAmount"/> es la suma de las asignaciones de descuento de la línea, sobre
/// <c>OriginalUnitPrice × Quantity</c>.
/// <para><see cref="IsCustom"/> marca una línea personalizada: la que el comercio escribió a mano, sin producto ni variante en
/// Shopify. Sólo lo es si la línea trae <b>explícitamente</b> los dos ids en <c>null</c> (REST <c>product_id</c> y
/// <c>variant_id</c>; GraphQL <c>variant</c> y <c>product</c>): una llave ausente no cuenta, porque Shopify real siempre las manda
/// y una fixture sin ellas dejaría todas las líneas como personalizadas. Una línea de un producto borrado conserva uno de los dos
/// ids y no es personalizada. <see cref="Title"/> es el nombre de la línea, con el que el comercio la asocia a una variante.</para>
/// <para><see cref="Title"/> e <see cref="IsCustom"/> tienen default para que los snapshots guardados antes de este cambio
/// (sin esas llaves) sigan deserializando.</para>
/// <para>Spec 2026-11-14 (D2): <see cref="Quantity"/> es la cantidad <b>vigente</b> (REST <c>current_quantity</c>, GraphQL
/// <c>currentQuantity</c>), la que queda después de las ediciones de Shopify; si la llave falta, es <c>quantity</c>.
/// <see cref="OriginalQuantity"/> es siempre <c>quantity</c>, la de cuando se creó la línea: sobre ella reparte Shopify el
/// descuento (<see cref="DiscountAmount"/>), así que el porcentaje se calcula con ella. <see cref="Id"/> es el id de la línea en
/// Shopify (el número del GID en GraphQL). Los dos son nulos en un payload guardado antes de este cambio.</para>
/// <para>Spec 2026-11-17 §4: <see cref="VariantId"/> es el id de la variante de Shopify (REST <c>variant_id</c>, GraphQL el número
/// del GID de <c>variant.id</c>); con él el resolver busca primero el vínculo de la tienda. Nulo en una personalizada y en un payload
/// guardado antes de este cambio.</para></summary>
public sealed record ShopifyLine(
    string? Sku,
    decimal Quantity,
    decimal OriginalUnitPrice,
    decimal DiscountAmount,
    string? Title = null,
    bool IsCustom = false,
    long? Id = null,
    decimal? OriginalQuantity = null,
    long? VariantId = null)
{
    /// <summary>Quitada en una edición de Shopify: vigente 0 con original &gt; 0. Un payload viejo (<see cref="OriginalQuantity"/>
    /// nulo) nunca lo es. Derivado: no se guarda en el payload.</summary>
    [JsonIgnore]
    public bool IsRemoved => Quantity == 0m && OriginalQuantity is > 0m;
}

/// <summary>Una línea de envío, retiradas incluidas: descartarlas es del importador (§6.2.2). <see cref="TaxAmount"/> es la suma
/// de sus <c>tax_lines</c>/<c>taxLines</c>.</summary>
public sealed record ShopifyShippingLine(string? Code, string? Title, decimal DiscountedPrice, decimal TaxAmount, bool IsRemoved);

/// <summary>El comprador: nombre del cliente de Shopify y email/teléfono del pedido, o los del cliente si el pedido no los trae.
/// Todo nulo en un pedido sin cliente.</summary>
public sealed record ShopifyBuyer(string? FirstName, string? LastName, string? Email, string? Phone);

/// <summary>Una dirección del pedido, de envío o de facturación. <see cref="ProvinceCode"/> es ISO 3166-2 sin el prefijo del país (V-4). <see cref="Company"/> es el
/// campo «Empresa» del checkout, que muchas tiendas reusan para pedir el documento (<see cref="ShopifyDocumentSources"/>).
/// <see cref="Zip"/> es el código postal (spec 2026-11-24); nulo también en un payload guardado antes de ese cambio.</summary>
public sealed record ShopifyAddress(
    string? Name,
    string? Address1,
    string? Address2,
    string? City,
    string? Province,
    string? ProvinceCode,
    string? CountryCode,
    string? Phone,
    string? Company = null,
    string? Zip = null)
{
    /// <summary>El payload se guardó antes de que el espejo leyera el zip y no tiene la clave: no se sabe cuál había. Distinto de
    /// <c>"zip": null</c>, que sí dice que no tenía. De un zip desconocido no sale ningún cambio. No es parte del payload: lo pone
    /// <see cref="ShopifyOrderIngestion.ReadPayload"/>, y <see cref="ShopifyOrderIngestion.WritePayload"/> vuelve a omitir la
    /// clave.</summary>
    [JsonIgnore]
    public bool ZipUnrecorded { get; init; }
}
