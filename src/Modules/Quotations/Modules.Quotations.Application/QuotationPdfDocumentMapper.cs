using System.Globalization;
using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Localization;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Arma el documento que se le manda a `qcode-pdf` a partir de la **misma** respuesta que
/// dibuja la pantalla. No vuelve a consultar nada: `QuotationResponseComposer` ya resolvió el
/// cliente, la empresa de la cuenta de cobro y el nombre de cada producto.
///
/// Que el PDF salga de ahí y no del agregado es deliberado: si la pantalla y el documento se
/// armaran por caminos distintos, terminarían diciendo cosas distintas de la misma cotización, y
/// la diferencia la descubriría el cliente.
///
/// Lo único que decide este mapeo es la forma de las líneas que el `.typ` imprime como texto
/// corrido. Esa lógica va acá y no en la plantilla porque Typst no tiene que saber qué hacer
/// cuando un cliente no tiene correo.
/// </summary>
public static class QuotationPdfDocumentMapper
{
    private const string ContactSeparator = " · ";
    private const string LocationSeparator = ", ";

    /// <summary>El <paramref name="calendar"/> es el del tenant de la cotización: la fecha de emisión
    /// se imprime en su día, no en el de UTC (spec 2026-09-17, punto 7). El <paramref name="numberFormat"/>
    /// es el del tenant y sólo decide los separadores (spec 2026-10-23, D-R1). Con <paramref name="hideItems"/> (tarjeta 554) el
    /// documento no lleva líneas ni imprime su tabla; es sólo para una cotización con plan (el llamador lo lee de
    /// <c>Quotation.PdfHidesItems</c>): una cotización sin plan no tiene otra cosa que imprimir que sus líneas.</summary>
    public static QuotationPdfDocument From(
        QuotationResponse quotation,
        TenantCalendar calendar,
        QuotationPdfLogo? logo,
        string? numberFormat = null,
        string? language = null,
        ProjectClientViewDto? projectView = null,
        bool hideItems = false)
    {
        var currency = Currencies.Get(quotation.Currency);
        var (thousands, decimals) = RegionalNumberFormat.Separators(numberFormat);
        return new(
            quotation.QuotationNumber,
            DateOnly.FromDateTime(calendar.ToLocal(quotation.CreatedAt).DateTime),
            quotation.ValidUntil,
            quotation.Client?.Name ?? string.Empty,
            quotation.Client?.Cuc ?? string.Empty,
            Join(ContactSeparator, quotation.Client?.Phone, quotation.Client?.Email),
            Join(LocationSeparator, quotation.Client?.Address, quotation.Client?.CityName),
            BillingFor(quotation.Parties, quotation.FinalConsumer),
            ShippingFor(quotation.Parties, quotation.IsStorePickup),
            quotation.IsStorePickup,
            AdvisorLabelFor(quotation.AdvisorName),
            quotation.Currency,
            currency.Symbol,
            currency.Decimals,
            BillingAccountFor(quotation.BillingAccount),
            quotation.PaymentMethod,
            hideItems ? [] : LinesFor(quotation.Items),
            quotation.Subtotal,
            quotation.DiscountAmount,
            quotation.TaxPercentage,
            quotation.TaxAmount,
            quotation.Total,
            quotation.RetentionAmount,
            WithholdingsFor(quotation.Withholdings, decimals),
            quotation.NetTotal,
            quotation.CustomerVatSurplus,
            logo,
            quotation.Shipping.Carrier?.Name,
            quotation.Shipping.ChargeMode,
            quotation.Shipping.FreightAmount,
            quotation.Shipping.FreightTaxPercentage,
            quotation.FreightSubtotal,
            quotation.FreightTaxAmount,
            quotation.PaymentMode == OrderPaymentModes.CashOnDelivery,
            ThousandsSeparator: thousands,
            DecimalSeparator: decimals,
            Language: SupportedLanguages.OrDefault(language),
            ProjectPlan: PlanFor(projectView),
            ShowItems: !hideItems);
    }

    /// <summary>
    /// El mismo documento para un pedido (owner: «layout único para cotización y pedido»), desde la
    /// misma respuesta que dibuja su pantalla (<see cref="OrderDetailResponse"/>) y por los mismos
    /// motivos que <see cref="From"/>. Todo sale del pedido —partes, cuenta de cobro, líneas, totales,
    /// envío—, nunca de la cotización de origen, que puede no existir (pedido manual o de Shopify).
    ///
    /// La emisión es la fecha del pedido (<see cref="OrderResponse.OrderDate"/>, spec 2026-11-16). No hay vigencia: un pedido
    /// no vence, y la plantilla omite el renglón con <see cref="QuotationPdfKind.Order"/>.
    /// </summary>
    public static QuotationPdfDocument FromOrder(
        OrderDetailResponse order,
        TenantCalendar calendar,
        QuotationPdfLogo? logo,
        string? numberFormat = null,
        string? language = null,
        IReadOnlyDictionary<Guid, string>? cityNames = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(calendar);
        var header = order.Order;
        var currency = Currencies.Get(header.Currency);
        var (thousands, decimals) = RegionalNumberFormat.Separators(numberFormat);
        return new(
            header.OrderNumber,
            // Spec 2026-11-16 §5: la fecha del pedido, que el asesor puede corregir; ya es un día del tenant.
            header.OrderDate,
            ValidUntil: null,
            order.Client?.Name ?? string.Empty,
            order.Client?.Cuc ?? string.Empty,
            Join(ContactSeparator, order.Client?.Phone, order.Client?.Email),
            Join(LocationSeparator, order.Client?.Address, order.Client?.CityName),
            OrderBillingFor(header, order.Client, cityNames),
            OrderShippingFor(header, order.Client, cityNames),
            header.IsStorePickup,
            AdvisorLabelFor(order.AdvisorName),
            header.Currency,
            currency.Symbol,
            currency.Decimals,
            BillingAccountFor(order.BillingAccount),
            header.PaymentMethod,
            LinesFor(order.Items),
            header.Subtotal,
            header.DiscountAmount,
            header.TaxPercentage,
            header.TaxAmount,
            header.Total,
            header.RetentionAmount,
            WithholdingsFor(order.Order.Withholdings, decimals),
            header.NetTotal,
            header.CustomerVatSurplus,
            logo,
            // Sin transportadora reconocida, el nombre con el que la tienda llamó al envío (spec de
            // Shopify §6.2.5): es lo único que dice cómo viaja el pedido. La pantalla lo muestra igual.
            header.Shipping.Carrier?.Name ?? header.Shipping.ExternalShippingTitle,
            header.Shipping.ChargeMode,
            header.Shipping.FreightAmount,
            header.Shipping.FreightTaxPercentage,
            header.FreightSubtotal,
            header.FreightTaxAmount,
            header.PaymentMode == OrderPaymentModes.CashOnDelivery,
            QuotationPdfKind.Order,
            thousands,
            decimals,
            Language: SupportedLanguages.OrDefault(language));
    }

    // Spec 2026-12-15 de precio: el plan sale de la vista del cliente, la misma que ve la pantalla, y el rótulo de cada hito se escribe
    // acá, en español, para que la plantilla sólo inserte texto.
    private static QuotationPdfProjectPlan? PlanFor(ProjectClientViewDto? view) =>
        view is null
            ? null
            : new(
                view.Settings.ShowHours,
                [
                    .. view.Phases.Select(phase => new QuotationPdfPlanPhase(
                        phase.Name, phase.Optional, phase.Price, phase.Hours, [.. phase.Items.Select(PlanItemFor)],
                        phase.DurationBusinessDays)),
                ],
                [.. view.Items.Select(PlanItemFor)],
                [
                    .. view.Milestones.Select(milestone => new QuotationPdfPlanMilestone(
                        milestone.Name, MilestoneWhen(milestone), milestone.Base, milestone.TaxAmount, milestone.Total)),
                ],
                new QuotationPdfPlanSupport(view.Support.Days, view.Support.Price, view.Support.TaxAmount),
                view.Assumptions,
                view.Exclusions,
                view.Totals.TotalBusinessDays);

    private static QuotationPdfPlanItem PlanItemFor(ProjectClientItemDto item) => new(item.Text, item.Detail, item.Hours);

    private static string MilestoneWhen(ProjectClientMilestoneDto milestone) => milestone.Trigger switch
    {
        nameof(ProjectMilestoneTrigger.Approval) => "Al aprobar",
        nameof(ProjectMilestoneTrigger.PhaseDelivery) =>
            string.IsNullOrWhiteSpace(milestone.PhaseName) ? "Al entregar la fase" : $"Al entregar {milestone.PhaseName}",
        nameof(ProjectMilestoneTrigger.Closing) => "Al cierre",
        nameof(ProjectMilestoneTrigger.Date) =>
            milestone.Date is { } date ? $"El {QuotationPdfSectionsBuilder.DateText(date)}" : "En la fecha acordada",
        _ => milestone.Name,
    };

    /// <summary>Las respuestas ya traen sólo las que aplicaron (<c>AppliedWithholdings</c>), en su orden: una fila
    /// del documento por cada una, rotulada con el nombre de la tasa y su porcentaje efectivo (spec ReteICA por empresa
    /// §7.9). Sin ninguna, sin filas.</summary>
    private static QuotationPdfWithholding[] WithholdingsFor(
        IReadOnlyList<WithholdingResponse> withholdings, string decimalSeparator) =>
        [
            .. withholdings.Select(withholding => new QuotationPdfWithholding(
                ScopedName(withholding), withholding.Amount, PercentageLabel(withholding.Percentage, decimalSeparator))),
        ];

    // Spec 2026-11-18 §4.4: dos tasas pueden compartir nombre y porcentaje si son de distinto alcance; el rótulo dice a qué
    // líneas aplica. Una sin alcance (All) sale con su nombre, como antes.
    private static string ScopedName(WithholdingResponse withholding) => withholding.AppliesTo switch
    {
        "Goods" => $"{withholding.Name} (bienes)",
        "Services" => $"{withholding.Name} (servicios)",
        _ => withholding.Name,
    };

    // Plan P10: el mismo patrón que HistoryFormat.Percentage, con el separador decimal del tenant. Un porcentaje no lleva
    // miles, así que basta el decimal.
    private static string PercentageLabel(decimal percentage, string decimalSeparator) =>
        percentage.ToString("0.###", new NumberFormatInfo { NumberDecimalSeparator = decimalSeparator }) + " %";

    /// <summary>
    /// Los importes que el cliente comprueba con la calculadora.
    ///
    /// <c>QuotationItemResponse.Subtotal</c> es la base <b>sin</b> IVA de la línea, mientras que
    /// <c>UnitPrice</c> viene <b>con</b> el impuesto adentro (<c>QuotationItem.Apply</c>).
    /// Imprimir esos dos juntos daba una fila que no multiplica: 12 × 35.900 no da 307.714. Acá
    /// el total de línea es <c>Subtotal + TaxAmount</c>, igual que <c>LineTotal</c> en el dominio: desde el
    /// 2026-11-23 el descuento de línea es sin IVA y ya no se puede restar del bruto con IVA.
    ///
    /// El unitario con descuento ya no se deriva acá: lo calcula la línea y viaja en el DTO
    /// (<c>QuotationItem.DiscountedUnitPriceUnder</c>, con la regla de redondeo del documento), desde que la pantalla lo muestra en una
    /// columna propia. Tenerlo en un solo lado es lo que evita que el PDF y la pantalla impriman
    /// números distintos.
    /// </summary>
    private static QuotationPdfLine LineFor(QuotationItemResponse item, bool withUnit) =>
        new(item.ProductName,
            item.Quantity,
            item.UnitPrice,
            item.DiscountPercentage,
            item.DiscountedUnitPrice,
            item.Subtotal + item.TaxAmount,
            withUnit ? SalesUnitLabels.Spanish(Enum.Parse<SalesUnit>(item.SalesUnit), item.Quantity) : null,
            item.ProductCode);

    /// <summary>
    /// Spec 2026-11-18 §6: con todas las líneas en <c>Unit</c> ninguna lleva unidad, para que el PDF de un tenant que no
    /// usa unidades salga idéntico al de antes. Con una sola distinta, todas la llevan, también las de «unidad»: una
    /// columna con la unidad en unas filas y en otras no se lee como un olvido.
    /// </summary>
    private static QuotationPdfLine[] LinesFor(IReadOnlyCollection<QuotationItemResponse> items)
    {
        var withUnit = items.Any(item => item.SalesUnit != nameof(SalesUnit.Unit));
        return [.. items.Select(item => LineFor(item, withUnit))];
    }

    /// <summary>Sin datos propios la parte se imprime como "los del cliente", en vez de repetir
    /// por tercera vez lo que el bloque Cliente ya muestra. <paramref name="cityNames"/> sólo lo pasa el pedido: la
    /// cotización no imprime la ciudad colombiana de una parte propia.</summary>
    private static QuotationPdfParty PartyFor(
        IReadOnlyCollection<QuotationPartyResponse> parties,
        QuotationPartyRole role,
        IReadOnlyDictionary<Guid, string>? cityNames)
    {
        var party = parties.FirstOrDefault(
            value => string.Equals(value.Role, role.ToString(), StringComparison.OrdinalIgnoreCase));

        return party is null
            ? new QuotationPdfParty(true, string.Empty, string.Empty, string.Empty)
            : new QuotationPdfParty(
                false,
                party.Name ?? string.Empty,
                Join(ContactSeparator, party.Phone, party.Email),
                // El código postal va tras la dirección (spec 2026-11-24; sólo la entrega lo trae). Fuera de Colombia la
                // parte guarda la ciudad como texto: se imprime después, con el país.
                IsForeign(party.Country)
                    ? Join(LocationSeparator, party.Address, party.PostalCode, Join(LocationSeparator, party.CityName, party.Country))
                    : Join(
                        LocationSeparator,
                        party.Address,
                        party.PostalCode,
                        party.CityId is { } cityId ? cityNames?.GetValueOrDefault(cityId) : null),
                // Sólo la facturación guarda documento (la entrega lo descarta en el dominio); una
                // fila anterior a la columna no tiene y queda vacío, que la plantilla no imprime.
                role == QuotationPartyRole.Billing ? party.IdentificationNumber ?? string.Empty : string.Empty);
    }

    private static bool IsForeign(string? country) =>
        !string.IsNullOrWhiteSpace(country)
        && !string.Equals(country, QuotationPartyDetails.ColombiaCountryCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Consumidor final no tiene fila de facturación —el dominio la prohíbe— pero
    /// tampoco es "los del cliente": la factura sale a otro nombre, con el documento del país de la empresa (el NIT
    /// genérico en Colombia, ninguno en España, donde se rotula «Factura simplificada»). Sin contacto ni dirección,
    /// que serían los del cliente real. Todo sale del <see cref="FinalConsumerResponse"/> de la respuesta, que ya
    /// resolvió <see cref="FinalConsumers.For"/>, el único lugar del backend donde vive la regla por país.</summary>
    private static QuotationPdfParty BillingFor(
        IReadOnlyCollection<QuotationPartyResponse> parties,
        FinalConsumerResponse? finalConsumer,
        IReadOnlyDictionary<Guid, string>? cityNames = null) =>
        finalConsumer is not null
            ? new QuotationPdfParty(
                false,
                finalConsumer.Name,
                string.Empty,
                string.Empty,
                finalConsumer.IdentificationNumber ?? string.Empty,
                finalConsumer.SimplifiedInvoice ? SimplifiedInvoiceNote : string.Empty)
            : PartyFor(parties, QuotationPartyRole.Billing, cityNames);

    private const string SimplifiedInvoiceNote = "Factura simplificada";

    private const string UnresolvedDelivery = "Dirección por confirmar";

    /// <summary>En el pedido, «los del cliente» van escritos (owner 2026-12-28): la frase no decía a qué dirección se
    /// refería. El nombre sigue la regla de <see cref="BilledPartyResolver"/>: la razón social si el pedido factura a ella
    /// o la persona es jurídica.</summary>
    private static QuotationPdfParty OrderBillingFor(
        OrderResponse order, QuotationClientResponse? client, IReadOnlyDictionary<Guid, string>? cityNames)
    {
        var party = BillingFor(order.Parties, order.FinalConsumer, cityNames);
        if (!party.SameAsCustomer || client is null)
        {
            return party;
        }

        return CustomerParty(client, BilledPartyResolver.CustomerName(
            order.BillingUsesBusinessName, client.PersonType == nameof(PartyPersonType.Juridica), client.Name, client.BusinessName));
    }

    /// <summary>Un pedido de Shopify sin parte de envío es uno cuya dirección no llegó, llegó incompleta o no se pudo
    /// resolver: decir que es la del cliente mandaría el paquete a otro lado.</summary>
    private static QuotationPdfParty OrderShippingFor(
        OrderResponse order, QuotationClientResponse? client, IReadOnlyDictionary<Guid, string>? cityNames)
    {
        var party = ShippingFor(order.Parties, order.IsStorePickup, cityNames);
        if (!party.SameAsCustomer)
        {
            return party;
        }

        if (order.Source == nameof(OrderSource.Shopify))
        {
            return new QuotationPdfParty(false, UnresolvedDelivery, string.Empty, string.Empty);
        }

        return client is null ? party : CustomerParty(client, client.Name);
    }

    // La dirección es el domicilio de la ficha, no la principal de la libreta: es la que usa el pedido sin parte propia.
    private static QuotationPdfParty CustomerParty(QuotationClientResponse client, string name) =>
        new(
            true,
            name,
            Join(ContactSeparator, client.Phone, client.Email),
            Join(LocationSeparator, client.Address, client.CityName, IsForeign(client.Country) ? client.Country : null));

    /// <summary>Recoger en tienda no tiene a dónde entregar: ni fila propia —el dominio la
    /// borra— ni "los del cliente", que se leería como "se entrega en la dirección del
    /// cliente". La parte sale vacía y quien dice qué pasa es <c>IsStorePickup</c>.</summary>
    private static QuotationPdfParty ShippingFor(
        IReadOnlyCollection<QuotationPartyResponse> parties,
        bool isStorePickup,
        IReadOnlyDictionary<Guid, string>? cityNames = null) =>
        isStorePickup
            ? new QuotationPdfParty(false, string.Empty, string.Empty, string.Empty)
            : PartyFor(parties, QuotationPartyRole.Shipping, cityNames);

    /// <summary>La ficha "Asesor" presenta a la persona sólo por su nombre. El PDF sale de la
    /// empresa, así que el correo nunca se imprime (decisión del owner, 2026-12-13, que reemplaza a
    /// D6 del spec 2026-09-11; es la regla al cliente de <c>MemberDisplayName</c>, en Bootstrapper,
    /// que un módulo no referencia). Sin nombre, vacío: <c>quotation.typ</c> ya lo resuelve. Un PDF
    /// ya generado conserva lo que imprimió: el caché sólo se invalida por <c>Quotation.Version</c>
    /// (spec 2026-09-11, D7).</summary>
    private static string AdvisorLabelFor(string? advisorName) =>
        string.IsNullOrWhiteSpace(advisorName) ? string.Empty : advisorName;

    private static QuotationPdfBillingAccount? BillingAccountFor(QuotationBillingResponse? billingAccount) =>
        billingAccount is { } account
            ? new QuotationPdfBillingAccount(
                // Null cuando la empresa se borró: el id es una referencia blanda entre módulos
                // y la cotización tiene que poder exportarse igual.
                account.CompanyName ?? string.Empty,
                account.CompanyTaxId,
                DocumentTypeLabels.For(account.CompanyDocumentType),
                account.CompanyAddress ?? string.Empty,
                account.CompanyPhone ?? string.Empty,
                // Null en una empresa sin cuenta (spec 2026-11-17 §4.2): la plantilla no pinta el bloque de pago.
                account.BankName,
                account.AccountNumber,
                account.Currency)
            : null;

    private static string Join(string separator, params string?[] parts) =>
        string.Join(
            separator,
            parts.Where(part => !string.IsNullOrWhiteSpace(part)));
}
