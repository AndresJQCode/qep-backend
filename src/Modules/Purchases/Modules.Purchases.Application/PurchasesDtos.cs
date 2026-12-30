using System.Text.Json.Serialization;

namespace Modules.Purchases.Application;

/// <summary>El proveedor de una fila de la lista: sólo lo que la grilla pinta, sin estado (la lista no ofrece acciones).</summary>
public sealed record PurchaseOrderSupplierRefDto(Guid Id, string Name);

/// <summary>
/// El proveedor del detalle. Trae <c>IsActive</c> porque la pantalla explica por qué «Enviar» respondería 422
/// <c>supplier_inactive</c> sin pedir el proveedor aparte (D-4). <c>IsLinked</c> (mayorista fase 3) dice si hoy es un
/// mayorista en QEP; el modo de la orden lo dice <see cref="PurchaseOrderDetailDto.Mode"/>, que es el que manda.
/// </summary>
public sealed record PurchaseOrderSupplierDto(Guid Id, string Name, bool IsActive, bool IsLinked = false);

/// <summary>Mayorista fase 3 (D-9): la foto de la lista del mayorista para pintar «base y descuento», todo con IVA incluido.</summary>
public sealed record PurchaseOrderListPriceDto(decimal BasePrice, decimal DiscountPercent, decimal UnitPrice);

/// <summary>Mayorista fase 3: el pedido que la orden creó en el mayorista. Null en una externa y en un borrador vinculado.</summary>
public sealed record PurchaseOrderLinkedDto(string OrderNumber);

/// <summary>
/// Mayorista fase 3 (adenda): los conteos del banner «2 líneas cambiaron… · 2 productos no estaban en tu catálogo», calculados
/// acá para que la pantalla no recorra las líneas.
/// <para>Una orden confirmada antes de la tarjeta 954 puede traer <c>confirmedWithChanges = false</c> con <c>ChangedLines</c> mayor
/// que 0: la bandera se guarda al confirmar y las líneas se calculan al leer.</para>
/// </summary>
public sealed record PurchaseOrderChangesDto(int ChangedLines, int AddedLines, int RejectedLines, int CreatedProducts);

/// <summary>
/// Tarjeta 613: el producto propio de una línea, con el código y el nombre <b>de hoy</b> del catálogo (no la foto que guardó la
/// línea). No es <see cref="OwnProductDto"/>: una línea nunca está pendiente de crear, así que no trae <c>pending</c>.
/// </summary>
public sealed record PurchaseOrderLineOwnProductDto(Guid VariantId, string Code, string Name);

/// <summary>Los dos modos de una orden (D-10), por nombre en el JSON.</summary>
public static class PurchaseOrderModes
{
    public const string External = "External";

    public const string Linked = "Linked";
}

/// <summary>Quién creó la orden con su nombre visible ya resuelto: la pantalla no cruza ids con el padrón.</summary>
public sealed record PurchaseOrderMemberDto(Guid MemberId, string Name);

/// <summary>
/// Una línea del detalle. Código, nombre y tasa son la foto que guardó la orden, no el catálogo de hoy. <c>LineStatus</c> y
/// <c>Subtotal</c> (sin IVA, con lo confirmado si existe) los calcula el backend: la pantalla nunca multiplica.
/// <c>UnitCost</c> y <c>Subtotal</c> son null en una orden vinculada que todavía no tiene precio (spec 2026-11-19).
/// <para>BFF: la foto es la única parte de la línea que se lee del catálogo de hoy, y viaja ya resuelta (URL pública) para que
/// la pantalla pinte la miniatura sin cruzar variantes ni conocer Storage. <c>ImageUrl</c> es la foto de la variante o la
/// portada del producto; <c>ThumbnailUrl</c>, la miniatura (320 px) del **mismo** archivo. <c>null</c> es sin foto (o sin
/// miniatura): nunca la de otro archivo. Sin variante propia (orden vinculada sin confirmar) salen de la variante del
/// mayorista, sólo mientras la relación deje ver su catálogo.</para>
/// </summary>
public sealed record PurchaseOrderLineDto(
    Guid Id,
    Guid? VariantId,
    string Code,
    string Name,
    decimal? Quantity,
    decimal? ConfirmedQuantity,
    decimal? UnitCost,
    decimal? ConfirmedUnitCost,
    decimal TaxRatePercent,
    string LineStatus,
    decimal? Subtotal,
    /// <summary>Mayorista fase 3: la variante del mayorista; null en una orden externa.</summary>
    Guid? SupplierVariantId = null,
    /// <summary>Mayorista fase 3: la foto de la lista; null en una externa y en una línea que agregó el mayorista.</summary>
    PurchaseOrderListPriceDto? ListPrice = null,
    /// <summary>Mayorista fase 3 (D-18): la variante propia la creó la confirmación.</summary>
    bool CreatedInCatalog = false,
    string? ImageUrl = null,
    string? ThumbnailUrl = null,
    /// <summary>
    /// Spec 2026-12-17: el unitario con IVA con que se calculó la línea vinculada (el confirmado si existe) y su total con IVA,
    /// como los imprime el pedido del mayorista. BFF: así el PDF y la pantalla muestran unitario × cantidad = total sin
    /// multiplicar ni conocer la cuenta. Null en una línea externa (su costo es sin IVA) y en una sin precio.
    /// </summary>
    decimal? UnitPriceWithTax = null,
    decimal? Total = null,
    /// <summary>
    /// Tarjeta 613: el producto propio de la línea con su código y nombre actuales, o <c>null</c> si no tiene o ya no existe.
    /// BFF: <b><c>ownProduct</c> nulo sólo se lee como «por vincular» en una orden confirmada y en una línea no rechazada</b>; en un
    /// borrador o una enviada todavía no hay nada que vincular en la orden, y una línea rechazada no se compra. La pantalla no
    /// decide «por vincular» por esto: lo cuenta el backend en <c>unlinkedLineCount</c>.
    /// </summary>
    PurchaseOrderLineOwnProductDto? OwnProduct = null,
    /// <summary>
    /// Tarjeta 941: por qué el mayorista cambió o quitó la línea. Lo escribió el mayorista y llega con la aprobación; <c>null</c>
    /// es sin motivo, una orden externa, una sin aprobar o una aprobada antes del cambio.
    /// </summary>
    string? ChangeReason = null);

/// <summary>
/// Subtotal sin IVA, IVA y total, ya redondeados por línea (<c>PurchaseOrderMath</c>): la pantalla no suma.
/// <para>Spec 2026-12-17 rama 1 (R7): una orden vinculada aprobada con envío, excedente de IVA o retenciones suma, como campos
/// <b>opcionales</b>, esa foto del pedido del mayorista: <c>FreightSubtotal</c> y <c>FreightTax</c> (el IVA del envío, 0 con
/// excedente), <c>VatSurplus</c> (el encabezado ignora el IVA: <c>Tax</c> viene en 0 y las líneas conservan el suyo),
/// <c>RetentionAmount</c>, <c>NetTotal</c> (lo que se paga después de retenciones: <c>Total</c> sigue siendo lo facturado) y el
/// desglose <c>Withholdings</c>. Quedan en <c>null</c> en una orden externa, en una aprobada antes del cambio y mientras la orden
/// no tiene precios: la pantalla pinta como hasta ahora.</para>
/// </summary>
public sealed record PurchaseOrderTotalsDto(
    decimal Subtotal,
    decimal Tax,
    decimal Total,
    decimal? FreightSubtotal = null,
    decimal? FreightTax = null,
    bool? VatSurplus = null,
    decimal? RetentionAmount = null,
    decimal? NetTotal = null,
    IReadOnlyList<PurchaseOrderWithholdingDto>? Withholdings = null);

/// <summary>Una retención del desglose: nombre, tasa en porcentaje (<c>2.5</c>), base sin IVA ni envío y monto retenido.</summary>
public sealed record PurchaseOrderWithholdingDto(string Name, decimal RatePercent, decimal Base, decimal Amount);

/// <summary>
/// Spec 2026-12-18 R6: el envío de una orden externa tal como se escribió (sin IVA y su IVA), para que el formulario de edición
/// lo repinte sin leerlo de <c>totals</c>.
/// </summary>
public sealed record PurchaseOrderFreightDto(decimal Subtotal, decimal Tax);

/// <summary>Un paso del ciclo con el nombre del miembro ya resuelto (<c>"Sin nombre"</c> si la membresía no está).</summary>
public sealed record PurchaseOrderHistoryDto(string Status, DateTimeOffset At, string ActorName);

/// <summary>
/// La orden completa para la pantalla de detalle (BFF): todo lo que pinta llega calculado. Los costos de las líneas van
/// <b>sin IVA</b> y el IVA se suma en los totales. <c>Totals</c> usa lo confirmado en las líneas que lo tienen y
/// <c>RequestedTotal</c> lo pedido. <c>AllowedActions</c> ya cruza estado y permisos (en minúscula, en el orden del contrato:
/// <c>"edit"</c>, <c>"delete"</c>, <c>"send"</c>, <c>"confirm"</c>, <c>"receive"</c>, <c>"cancel"</c>); sin
/// <c>purchases.order.manage</c> llega vacío. <c>Totals</c> y <c>RequestedTotal</c> son null en una orden vinculada que todavía no
/// tiene precio, y <c>RequestedTotal</c> sigue null después de aprobarse si nació sin precio (spec 2026-11-19).
/// </summary>
public sealed record PurchaseOrderDetailDto(
    Guid Id,
    string Number,
    string Status,
    bool ConfirmedWithChanges,
    long Version,
    PurchaseOrderSupplierDto Supplier,
    string Currency,
    string? Notes,
    PurchaseOrderMemberDto CreatedBy,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PurchaseOrderLineDto> Lines,
    PurchaseOrderTotalsDto? Totals,
    decimal? RequestedTotal,
    IReadOnlyList<PurchaseOrderHistoryDto> History,
    IReadOnlyList<string> AllowedActions,
    /// <summary>Mayorista fase 3 (adenda): <c>External</c> o <c>Linked</c>, el modo fijado al guardar (D-10). La pantalla
    /// decide por esto, nunca por <c>supplier.isLinked</c>.</summary>
    string Mode = PurchaseOrderModes.External,
    PurchaseOrderLinkedDto? Linked = null,
    PurchaseOrderChangesDto? Changes = null,
    /// <summary>Correo al proveedor: el último intento y el correo con que se mandaría hoy. Un backend anterior no lo manda.</summary>
    PurchaseOrderEmailDto? Email = null,
    /// <summary>Spec 2026-11-19: false en una orden vinculada que nació sin precio y todavía no se aprueba (<c>order.HasPrices</c>);
    /// ausente = backend viejo = se muestran. Nada se enmascara acá: lo que no está, no está.</summary>
    bool ShowPrices = true,
    /// <summary>
    /// Spec 2026-12-18 R6: lo que se escribió a mano en una orden externa, tal cual, para repintar el formulario. Null en una
    /// vinculada (su envío y retenciones vienen del mayorista y van en <c>totals</c>) y en una externa sin envío o sin
    /// retenciones. BFF: el formulario no tiene que sacarlos de las cifras de <c>totals</c>.
    /// </summary>
    PurchaseOrderFreightDto? Freight = null,
    IReadOnlyList<PurchaseOrderWithholdingDto>? Withholdings = null,
    /// <summary>
    /// Tarjeta 613: cuántas líneas están por vincular (confirmadas y sin producto propio; <b>líneas, no productos</b>: dos líneas del
    /// mismo producto suman 2 y se resuelven juntas). 0 si no hay o si no aplica. BFF: el conteo lo da el backend porque la pantalla
    /// no ve el catálogo para saber si el producto de una línea todavía existe.
    /// </summary>
    int UnlinkedLineCount = 0,
    /// <summary>
    /// Tarjeta 613: por qué no se ofrece «Recibir» (<see cref="Modules.Purchases.Domain.PurchaseOrderReceiveBlockedReason"/> por su
    /// nombre) o <c>null</c>. Depende sólo de las líneas, también lo ve quien no puede gestionar (la pantalla muestra el estado sin
    /// botones); con el WMS recibiendo y todo vinculado es <c>null</c> y <c>receive</c> sigue sin ofrecerse, como antes.
    /// </summary>
    string? ReceiveBlockedReason = null);

/// <summary>
/// <c>Status</c> (<c>Sent</c>, <c>Failed</c> o <c>NoRecipient</c>), <c>To</c> y <c>At</c> son del último intento y llegan nulos
/// mientras no haya habido uno. <c>Recipient</c> es el correo actual del proveedor (nulo si no tiene): el diálogo de envío lo
/// muestra antes de enviar.
/// </summary>
public sealed record PurchaseOrderEmailDto(string? Status, string? To, DateTimeOffset? At, string? Recipient);

/// <summary>
/// Una fila de la lista. <c>Total</c> sigue la regla de <c>totals.total</c> del detalle y <c>LineCount</c> viene contado, para
/// que la grilla no pida el detalle de cada orden. <c>Total</c> es null mientras la orden no tiene precio (spec 2026-11-19).
/// </summary>
public sealed record PurchaseOrderSummaryDto(
    Guid Id,
    string Number,
    string Status,
    bool ConfirmedWithChanges,
    PurchaseOrderSupplierRefDto Supplier,
    string Currency,
    decimal? Total,
    DateTimeOffset CreatedAt,
    int LineCount,
    /// <summary>Mayorista fase 3: si la orden va a un mayorista vinculado, y el modo por nombre (adenda).</summary>
    bool IsLinked = false,
    string Mode = PurchaseOrderModes.External,
    /// <summary>Spec 2026-11-19: false cuando la orden todavía no tiene precio (<c>total</c> es entonces null).</summary>
    bool ShowPrices = true);

/// <summary>
/// Cuántas órdenes hay en cada estado con los filtros de la lista salvo <c>status</c>, para las pestañas (D-18). Las claves del
/// contrato son el nombre del estado tal cual (<c>Draft</c>…<c>Cancelled</c>) y <c>all</c> en minúscula, así que cada
/// propiedad lleva su <c>JsonPropertyName</c> explícito y la política camelCase de la API no las toca. Siempre vienen las seis,
/// también en cero; <c>All</c> es la suma de las cinco.
/// </summary>
public sealed record PurchaseOrderStatusCountsDto(
    [property: JsonPropertyName("Draft")] int Draft,
    [property: JsonPropertyName("Sent")] int Sent,
    [property: JsonPropertyName("Confirmed")] int Confirmed,
    [property: JsonPropertyName("Received")] int Received,
    [property: JsonPropertyName("Cancelled")] int Cancelled,
    [property: JsonPropertyName("all")] int All);

/// <summary>El sobre de paginación de <c>GET /suppliers</c> más <c>Counts</c>, que la pantalla nunca suma.</summary>
public sealed record PurchaseOrdersResponse(
    IReadOnlyCollection<PurchaseOrderSummaryDto> Items,
    int Total,
    int Page,
    int PageSize,
    PurchaseOrderStatusCountsDto Counts);

/// <summary>
/// Una línea de la vista previa: lo que el alta guardaría (código, nombre y tasa actuales del catálogo) y su subtotal sin IVA.
/// </summary>
public sealed record PurchaseOrderPreviewLineDto(
    Guid VariantId,
    string Code,
    string Name,
    decimal TaxRatePercent,
    decimal? Subtotal,
    /// <summary>Mayorista fase 3: con proveedor vinculado, <c>VariantId</c> es la del mayorista y esto su precio de lista.</summary>
    PurchaseOrderListPriceDto? ListPrice = null);

/// <summary>
/// La vista previa del formulario (con debounce): misma aritmética que el alta (D-19), así el total que se ve es el que se
/// guarda. Las líneas vuelven en el orden del cuerpo.
/// </summary>
/// <remarks>Mayorista fase 3: <c>Currency</c> es la moneda efectiva (la del mayorista con proveedor vinculado, D-11). Spec
/// 2026-11-19: con la lista del mayorista oculta (flag vivo al consultar), <c>Subtotal</c>, <c>ListPrice</c> y <c>Totals</c> van
/// <c>null</c> y <c>ShowPrices</c> es <c>false</c>; los totales se calculan igual, sólo el DTO los omite.</remarks>
public sealed record PurchaseOrderPreviewDto(
    IReadOnlyList<PurchaseOrderPreviewLineDto> Lines,
    PurchaseOrderTotalsDto? Totals,
    string Currency,
    bool ShowPrices = true);

/// <summary>
/// Una línea del cuerpo: la variante, la cantidad y el costo unitario sin IVA. Mayorista fase 3 (D-11): con proveedor vinculado
/// la variante es del mayorista y el costo se ignora (sale de la lista); con proveedor externo el costo sigue siendo obligatorio.
/// </summary>
public sealed record PurchaseOrderLineInput(Guid VariantId, decimal Quantity, decimal? UnitCost);

/// <summary>Spec 2026-12-18 R1: el envío de una orden externa, escrito a mano: sin IVA y su IVA. El sistema no calcula el IVA.</summary>
public sealed record PurchaseOrderFreightInput(decimal Subtotal, decimal Tax);

/// <summary>Spec 2026-12-18 R1: una retención escrita a mano: nombre, tasa en porcentaje, base y monto. El sistema no calcula el monto.</summary>
public sealed record PurchaseOrderWithholdingInput(string Name, decimal RatePercent, decimal Base, decimal Amount);

/// <summary>
/// El cuerpo de <c>POST /</c>, <c>PUT /{id}</c> y <c>POST /preview</c>: un solo record porque el contrato dice «igual que
/// POST». Código, nombre y tasa no viajan: los pone el backend desde el catálogo.
/// </summary>
public sealed record PurchaseOrderWriteRequest(
    Guid SupplierId,
    string Currency,
    string? Notes,
    IReadOnlyList<PurchaseOrderLineInput> Lines,
    PurchaseOrderFreightInput? Freight = null,
    IReadOnlyList<PurchaseOrderWithholdingInput>? Withholdings = null);

/// <summary>
/// El cuerpo de <c>POST /{orderId}/lines/{lineId}/link</c> (tarjeta 613): uno solo de <c>VariantId</c> (un producto propio) o
/// <c>NewProduct</c> (uno que se crea en el momento).
/// </summary>
public sealed record LinkPurchaseOrderLineRequest(Guid? VariantId, NewSupplierProductRequest? NewProduct);

/// <summary>Lo que el proveedor confirmó para una línea. Cantidad 0 la rechaza; el costo va igual (D-9).</summary>
public sealed record PurchaseOrderLineConfirmationInput(Guid LineId, decimal ConfirmedQuantity, decimal ConfirmedUnitCost);

/// <summary>El cuerpo de <c>POST /{id}/confirm</c>: todas las líneas de la orden, cada una una vez.</summary>
public sealed record ConfirmPurchaseOrderRequest(IReadOnlyList<PurchaseOrderLineConfirmationInput> Lines);
