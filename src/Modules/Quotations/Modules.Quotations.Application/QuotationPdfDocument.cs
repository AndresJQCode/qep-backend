using System.Text.Json.Serialization;
using BuildingBlocks.Domain.Localization;

namespace Modules.Quotations.Application;

/// <summary>
/// Todo lo que el PDF de una cotización imprime, ya resuelto: nombres de cliente, de producto y
/// de ciudad, y las partes de facturación y entrega tal como se leen. Quien lo dibuja no vuelve
/// a consultar nada — si el cliente o el producto cambiaron después de cotizar, el documento
/// sigue diciendo lo que se cotizó.
///
/// Es el modelo que antes vivía en el navegador (<c>QuotePdfData</c>, <c>quote-pdf.ts</c>).
/// Se mudó entero acá: el documento que se le manda al cliente no puede depender de qué pantalla
/// lo pidió ni de qué versión del frontend estaba abierta.
/// </summary>
public sealed record QuotationPdfDocument(
    string QuotationNumber,
    /// <summary>La fecha de emisión en el día del tenant, sin hora (spec 2026-09-17, punto 7). La
    /// calcula el mapeo: la plantilla la imprime tal cual y no decide husos.</summary>
    DateOnly IssuedOn,
    DateOnly? ValidUntil,
    string CustomerName,
    string CustomerCuc,
    /// <summary>Teléfono y correo en una línea, ya unidos.</summary>
    string CustomerContact,
    /// <summary>Dirección y ciudad en una línea, ya unidas.</summary>
    string CustomerLocation,
    QuotationPdfParty Billing,
    QuotationPdfParty Shipping,
    /// <summary>El cliente recoge en la tienda: el documento imprime "Recoger en tienda" donde
    /// iría la entrega. Con esto <see cref="Shipping"/> sale vacía y sin
    /// <c>SameAsCustomer</c>, para que nada la lea como "se entrega en la dirección del
    /// cliente".</summary>
    bool IsStorePickup,
    string AdvisorLabel,
    /// <summary>La moneda de todos los importes del documento, la de la cuenta de cobro: un PDF
    /// que cobra a una cuenta en dólares imprime dólares.</summary>
    string Currency,
    /// <summary>The currency symbol printed before every amount (spec D8: fixed per currency).</summary>
    string Symbol,
    /// <summary>How many decimals the amounts print with: 0 for COP, 2 for USD/EUR.</summary>
    int Decimals,
    /// <summary>A nombre de quién y a qué cuenta se paga. Nulo si la cotización todavía no
    /// eligió cuenta: el documento sale igual, sin ese pie.</summary>
    QuotationPdfBillingAccount? BillingAccount,
    string? PaymentMethod,
    IReadOnlyList<QuotationPdfLine> Items,
    /// <summary>La base sin IVA de todo el documento. El precio de los productos viene con el
    /// impuesto adentro, así que esto es <b>menos</b> que la suma de las líneas, no más.</summary>
    decimal Subtotal,
    /// <summary>La suma de los descuentos de línea. Para un mayorista que revende a valor
    /// público es, exactamente, lo que se gana: por eso el documento la imprime.</summary>
    decimal DiscountAmount,
    decimal TaxPercentage,
    decimal TaxAmount,
    decimal Total,
    /// <summary>Retención en la fuente que el cliente le retiene al vendedor (2,5% de la base
    /// sin IVA). Cero cuando el cliente no la practica. No resta del <see cref="Total"/>, que
    /// sigue siendo lo facturado — resta del <see cref="NetTotal"/>.</summary>
    decimal RetentionAmount,
    /// <summary>Una fila por retención que aplicó, en su orden, rotulada con el nombre de la tasa (spec impuestos por
    /// tipo §9.3, F-1). Vacía cuando no hay retención: la plantilla no imprime fila ni «Neto a pagar». Su suma es
    /// <see cref="RetentionAmount"/>.</summary>
    IReadOnlyList<QuotationPdfWithholding> Withholdings,
    /// <summary>Lo que efectivamente se paga en efectivo: <see cref="Total"/> menos la
    /// retención. Igual al total cuando no hay retención.</summary>
    decimal NetTotal,
    /// <summary>El cliente tiene excedente de IVA y por eso el impuesto da cero. Viaja para que
    /// el documento pueda decirlo: un IVA en cero sin explicación se lee como error de
    /// cálculo.</summary>
    bool CustomerVatSurplus,
    /// <summary>El logo del tenant, o null sin logo — el request a qcode-pdf no cambia de forma
    /// en ese caso (spec 2026-09-19). `Content` lleva [JsonIgnore]: viaja sólo como asset
    /// (`QCodePdfRenderer`), nunca duplicado en base64 dentro de `data`.</summary>
    QuotationPdfLogo? Logo,
    /// <summary>Nombre de la transportadora; null sin envío o sin transportadora elegida.</summary>
    string? CarrierName = null,
    /// <summary>Nombre del modo (<c>Charged</c>, <c>Free</c>, <c>OnDelivery</c>) o null sin envío. La
    /// plantilla decide qué renglón imprime según este valor: el mapeo no arma textos.</summary>
    string? FreightChargeMode = null,
    /// <summary>El valor bruto digitado (IVA adentro). Con <c>OnDelivery</c> es sólo informativo.</summary>
    decimal FreightAmount = 0m,
    int FreightTaxPercentage = 0,
    /// <summary>La base del envío sin IVA; 0 salvo en <c>Charged</c>.</summary>
    decimal FreightSubtotal = 0m,
    decimal FreightTaxAmount = 0m,
    /// <summary>Pago contra entrega: la plantilla imprime «Forma de pago: Contraentrega».</summary>
    bool CashOnDelivery = false,
    /// <summary>Qué documento es. Un solo layout para cotización y pedido (owner): la plantilla sólo
    /// cambia el nombre del documento y omite la vigencia, que un pedido no tiene. Default
    /// <see cref="QuotationPdfKind.Quotation"/> para que el PDF de la cotización no cambie.</summary>
    QuotationPdfKind Kind = QuotationPdfKind.Quotation,
    /// <summary>El separador de miles del formato numérico del tenant. El símbolo y los decimales de la
    /// moneda siguen saliendo de <c>Currencies</c> (spec 2026-10-23, D-R4): esto sólo decide los separadores.</summary>
    string ThousandsSeparator = ".",
    /// <summary>El separador decimal del formato numérico del tenant; ver <see cref="ThousandsSeparator"/>.</summary>
    string DecimalSeparator = ",",
    /// <summary>Las secciones configurables del tenant ya resueltas para este documento (spec 2026-11-16 §5.3), o null sin
    /// secciones. No las arma el mapper sino el proveedor, que es quien lee el contenido del tenant
    /// (<see cref="QuotationPdfSectionsBuilder.Build"/>).</summary>
    QuotationPdfSections? Sections = null,
    /// <summary>El idioma del tenant (spec 2026-11-22, i18n): <c>es-419</c> o <c>es-ES</c>. La plantilla decide con él el
    /// nombre del documento («Cotización» o «Presupuesto»), su concordancia y el rótulo del asesor («Comercial» en España).
    /// El documento es del tenant, no de quien lo descarga.</summary>
    string Language = SupportedLanguages.Default,
    /// <summary>El alcance de un proyecto (spec 2026-11-26 §6.5); null en un documento estándar.</summary>
    QuotationPdfScope? Scope = null,
    /// <summary>El plan de una cotización de proyecto con alcance en horas (spec 2026-12-15 de precio): fases, plan de pagos, soporte,
    /// supuestos y exclusiones, tal como los ve el cliente; null en las demás. Sale de <see cref="ProjectClientViewDto"/>, nunca del
    /// detalle del líder: ni tarifas, ni sugerido, ni comentarios, ni lo que pidió el cliente.</summary>
    QuotationPdfProjectPlan? ProjectPlan = null,
    /// <summary>Si la plantilla dibuja la tabla de líneas. Es false sólo en una cotización con plan cuya vista oculta el precio de las
    /// fases (tarjeta 554): con una variante por fase, la tabla deja deducir ese precio. Con false, <see cref="Items"/> va vacío,
    /// como <see cref="Shipping"/> con <see cref="IsStorePickup"/>: los precios de línea no viajan a <c>qcode-pdf</c>.</summary>
    bool ShowItems = true);

/// <summary>
/// Viaja como texto (<c>"Quotation"</c> / <c>"Order"</c>) en <c>data.kind</c>: la plantilla compara
/// con el nombre, y un número la ataría al orden de este enum sin que el compilador lo vea.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuotationPdfKind>))]
public enum QuotationPdfKind
{
    Quotation,
    Order
}

/// <summary>El alcance de un documento de proyecto como se imprime bajo la tabla de líneas (spec 2026-11-26 §6.5): fases
/// e ítems en el orden en que se escribieron, en texto plano y sin ids.</summary>
/// <param name="ShowPhasePrices">Sólo con precio por fase: con precio global, el único precio es el de la línea.</param>
/// <param name="Items">Los ítems sueltos, que van después de las fases.</param>
public sealed record QuotationPdfScope(
    bool ShowPhasePrices,
    IReadOnlyList<QuotationPdfScopePhase> Phases,
    IReadOnlyList<QuotationPdfScopeItem> Items);

/// <summary>Una fase del alcance. <c>Price</c> con IVA incluido; null en precio global o mientras falte.</summary>
public sealed record QuotationPdfScopePhase(string Name, decimal? Price, IReadOnlyList<QuotationPdfScopeItem> Items);

public sealed record QuotationPdfScopeItem(string Text);

/// <summary>
/// El plan de una cotización de proyecto como se imprime (spec 2026-12-15 de precio): el alcance con «Opcional», precio y horas según
/// lo que el líder deja ver, el plan de pagos con el rótulo de cada hito ya escrito en español, el soporte y las notas. En texto plano:
/// la plantilla los inserta como cadena y nunca como markup.
/// </summary>
/// <param name="ShowHours">Si el cliente ve las horas: sin ellas, <c>Hours</c> viaja nulo en fases y pasos.</param>
/// <param name="Items">Los ítems sueltos, que van después de las fases.</param>
public sealed record QuotationPdfProjectPlan(
    bool ShowHours,
    IReadOnlyList<QuotationPdfPlanPhase> Phases,
    IReadOnlyList<QuotationPdfPlanItem> Items,
    IReadOnlyList<QuotationPdfPlanMilestone> Milestones,
    QuotationPdfPlanSupport Support,
    string Assumptions,
    string Exclusions);

/// <summary><c>Price</c> antes de IVA y nulo cuando la vista lo oculta (salvo una fase opcional, que siempre lo trae).</summary>
public sealed record QuotationPdfPlanPhase(
    string Name, bool Optional, decimal? Price, decimal? Hours, IReadOnlyList<QuotationPdfPlanItem> Items);

public sealed record QuotationPdfPlanItem(string Text, string? Detail, decimal? Hours);

/// <summary>Un cobro del plan de pagos. <c>When</c> es el rótulo ya escrito («Al aprobar», «Al entregar Construcción», «Al cierre» o
/// «El 15 de enero de 2027»).</summary>
public sealed record QuotationPdfPlanMilestone(string Name, string When, decimal Base, decimal TaxAmount, decimal Total);

public sealed record QuotationPdfPlanSupport(int Days, decimal? Price, decimal TaxAmount);

/// <summary>Una retención que aplicó, tal como el documento la imprime: el nombre de la tasa, lo que resta y su porcentaje
/// efectivo ya escrito (spec ReteICA por empresa §7.9, R13).</summary>
/// <param name="PercentageLabel">El porcentaje efectivo con el separador decimal del tenant, hasta tres decimales sin ceros
/// de sobra, más « %» («0,966 %», «4 %»). Lo arma el mapper y no Typst porque la plantilla no sabe del tenant; el del
/// catálogo de una tasa editada no se imprime: el cliente comprueba el monto con el efectivo.</param>
public sealed record QuotationPdfWithholding(string Name, decimal Amount, string PercentageLabel);

/// <summary>Una parte del documento: a quién se le factura, o a quién se le entrega.</summary>
/// <param name="SameAsCustomer">
/// Sin datos propios: se imprime una línea que lo dice, en vez de repetir por tercera vez lo que
/// el bloque "Cliente" ya muestra.
/// </param>
/// <param name="TaxId">
/// El documento de la parte de facturación: el del consumidor final del país de la empresa
/// (<c>FinalConsumers.For</c>; vacío donde no hay uno genérico) o el que se cargó en una facturación con datos
/// propios (<c>QuotationParty.IdentificationNumber</c>). Vacío en la entrega y en las filas
/// guardadas antes de que existiera el número. Va aparte y no pegado a <see cref="Contact"/>: la plantilla parte el contacto
/// por " · " y el NIT necesita su rótulo. Default vacío para que las partes que no lo tienen no
/// tengan que decirlo.
/// </param>
/// <param name="DocumentNote">
/// El rótulo del documento bajo el nombre: «Factura simplificada» en el consumidor final de una empresa que la emite
/// (<c>FinalConsumerResponse.SimplifiedInvoice</c>). Vacío en el resto; la plantilla no imprime el renglón.
/// </param>
public sealed record QuotationPdfParty(
    bool SameAsCustomer,
    string Name,
    string Contact,
    string Location,
    string TaxId = "",
    string DocumentNote = "");

public sealed record QuotationPdfBillingAccount(
    string CompanyName,
    string? CompanyTaxId,
    /// <summary>Rótulo que antecede al documento de la empresa («NIT», «NIF»…).</summary>
    string CompanyDocumentLabel,
    /// <summary>Dirección y teléfono del membrete, vacíos si la empresa no los cargó — el
    /// documento no inventa un renglón que no tiene qué decir.</summary>
    string CompanyAddress,
    string CompanyPhone,
    /// <summary>Null, junto con <see cref="AccountNumber"/>, en una empresa sin cuenta (spec 2026-11-17 §4.2): el membrete
    /// sigue y el bloque de pago no se pinta.</summary>
    string? BankName,
    string? AccountNumber,
    string Currency);

/// <summary>
/// Una línea tal como el documento la imprime. Los tres importes están en la misma unidad —con
/// IVA adentro— a propósito: son las tres celdas de una fila que el cliente comprueba a mano, y
/// la comprobación es <c>DiscountedUnitPrice × Quantity = LineTotal</c>.
///
/// Acá no viaja <c>QuotationItem.Subtotal</c>, que es la base <b>sin</b> IVA de la línea. Ese
/// número es correcto y es lo que el encabezado suma, pero puesto al lado de un unitario que sí
/// trae impuesto da una fila que no multiplica.
///
/// <c>ProductName</c> es el nombre visible de la variante vendida («Camiseta – M»; el nombre del producto si
/// no tiene opciones), tal como lo resuelve <c>QuotationItemProductLabel</c>: la foto de la línea una vez la
/// cotización salió del borrador. Conserva el nombre <c>productName</c> para que la plantilla del PDF no cambie
/// (spec 2026-10-20 variantes §7).
/// </summary>
public sealed record QuotationPdfLine(
    string ProductName,
    decimal Quantity,
    /// <summary>Precio de lista con IVA incluido, snapshot al cotizar. La referencia comercial
    /// lo llama "valor público": es contra este precio que se mide el descuento.</summary>
    decimal UnitPrice,
    decimal DiscountPercentage,
    /// <summary>Lo que cuesta cada unidad ya con el descuento aplicado.</summary>
    decimal DiscountedUnitPrice,
    /// <summary>Lo que se cobra por la línea entera, IVA adentro.</summary>
    decimal LineTotal,
    /// <summary>La unidad junto a la cantidad («horas», «servicio», «unidades»), ya en español y con el plural resuelto
    /// (spec 2026-11-18 §6). Texto plano que la plantilla imprime como cadena. Null en todas las líneas de un documento
    /// cuyas líneas son todas <c>Unit</c>: así el PDF de un tenant que no usa unidades sale idéntico al de antes.</summary>
    string? Unit = null,
    /// <summary>Código del producto de la línea, ya resuelto por el composer. Sólo lo imprime la tabla del pedido (columna
    /// «Código»); la de la cotización no cambia. Null si la línea no lo tiene: la celda queda vacía.</summary>
    string? ProductCode = null);

/// <summary>
/// Puerto hacia quien sabe dibujar un PDF. La implementación vive en Infrastructure porque
/// arrastra una librería de renderizado; Application sólo arma el documento y pide los bytes.
/// </summary>
public interface IQuotationPdfRenderer
{
    Task<byte[]> RenderAsync(
        QuotationPdfDocument document, CancellationToken cancellationToken);
}

/// <summary>
/// El logo tal como lo necesita `qcode-pdf`: el nombre del asset (`logo.png`, `logo.jpg`,
/// `logo.webp`, según la extensión del original) y sus bytes. `FileName` es lo único que
/// `data.logo.fileName` expone a la plantilla; `Content` va aparte, en `assets`.
/// </summary>
public sealed record QuotationPdfLogo(string FileName, [property: JsonIgnore] byte[] Content);
