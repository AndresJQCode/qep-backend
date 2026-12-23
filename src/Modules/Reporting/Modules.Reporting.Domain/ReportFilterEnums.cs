namespace Modules.Reporting.Domain;

/// <summary>
/// El estado de pago por el que se puede filtrar el reporte de pedidos. Son exactamente los cuatro
/// valores de <c>OrderPaymentStatus</c> en Quotations, redeclarados acá y no referenciados: el
/// dominio de un módulo de negocio no referencia el dominio de otro — mismo criterio que
/// <c>Quotations.MemberId</c> frente al <c>MembershipId</c> de Tenancy.
/// <see cref="PendingVerification"/> («Por verificar», spec 2026-11-10 §3.2) va al final.
/// </summary>
public enum OrderPaymentStatusFilter
{
    FullPaymentReceived,
    PartialPaymentReceived,
    PaymentPending,
    PendingVerification
}

/// <summary>
/// El origen por el que se puede filtrar el reporte de pedidos: los tres valores de
/// <c>OrderSource</c> en Quotations más <see cref="Pos"/>, que no es un pedido sino una venta de
/// mostrador de <c>pos.sales</c> (spec 2026-10-23 §2), y <see cref="Project"/>, que tampoco lo es: es un
/// cobro facturado de un proyecto (<c>projects.project_charges</c>, spec 2026-12-22, tarjeta 666). Ver
/// <see cref="OrderPaymentStatusFilter"/> sobre por qué se redeclara.
///
/// **El orden de los valores es contrato** (Store va después de Pos para no mover el de <c>bySource</c>): es el orden fijo en que viaja <c>bySource</c> en el
/// resumen. Agregar un origen es agregarlo al final.
///
/// <see cref="Project"/> sólo lo aceptan los informes de ventas (pedidos y su resumen); el de margen lo rechaza
/// porque la rentabilidad de un proyecto es de otra rebanada.
/// </summary>
public enum OrderSourceFilter
{
    Quotation,
    Manual,
    Shopify,
    Pos,
    Store,
    Wholesale,
    Project
}

/// <summary>
/// Los seis estados de <c>QuotationStatus</c>. Ver <see cref="OrderPaymentStatusFilter"/> sobre
/// por qué se redeclaran.
///
/// <see cref="Converted"/> es la cotización que ya terminó en pedido. Las que se convirtieron antes de
/// que existiera <see cref="Converted"/> siguen en <see cref="Sent"/> (no hubo backfill), así que para
/// "las cotizaciones que terminaron en pedido" el reporte que no se equivoca sigue siendo el de pedidos.
/// <see cref="Approved"/> (spec 2026-12-15, Proyectos) es la cotización de proyecto que el cliente aprobó:
/// la escribirá la rebanada 5, y el informe ya la cuenta para que un pod de esta versión pueda leerla.
/// No es el «Approved» del pedido.
/// </summary>
public enum QuotationStatusFilter
{
    Draft,
    Sent,
    Expired,
    Voided,
    Converted,
    Approved
}

/// <summary>The two values of Catalog's <c>ProductPriceField</c>; a base-price row says its
/// currency in its own column. See <see cref="OrderPaymentStatusFilter"/> on why the enum is
/// redeclared here.</summary>
public enum PriceChangeField
{
    PriceBase,
    ScaleDiscount
}

/// <summary>
/// Traduce el texto que llega por query string al enum de filtro.
///
/// **Un valor que no se reconoce falla, no cae en un default**: elegir un estado en silencio le
/// cambia el reporte a quien lo pidió sin que se entere. Mismo criterio que
/// <c>IdentificationTypeParser</c> en Customers.
///
/// La comparación es exacta y sensible a mayúsculas: los valores del contrato viajan en
/// PascalCase (<c>FullPaymentReceived</c>), que es como los serializa el resto de la API.
/// </summary>
public static class ReportFilterParser
{
    public static bool TryParsePaymentStatus(string? value, out OrderPaymentStatusFilter parsed) =>
        TryParse(value, out parsed);

    public static bool TryParseSource(string? value, out OrderSourceFilter parsed) =>
        TryParse(value, out parsed);

    public static bool TryParseQuotationStatus(string? value, out QuotationStatusFilter parsed) =>
        TryParse(value, out parsed);

    public static bool TryParsePriceChangeField(string? value, out PriceChangeField parsed) =>
        TryParse(value, out parsed);

    /// <summary>El valor parseado, o <c>null</c> si no vino ninguno. Un texto presente pero
    /// inválido tira <see cref="ReportingDomainException"/>: el validador de FluentValidation lo
    /// atrapa antes con el nombre del campo, y esto es la red de abajo.</summary>
    public static OrderPaymentStatusFilter? ParsePaymentStatus(string? value) =>
        Parse<OrderPaymentStatusFilter>(value, "paymentStatus");

    /// <summary>Ver <see cref="ParsePaymentStatus"/>.</summary>
    public static OrderSourceFilter? ParseSource(string? value) =>
        Parse<OrderSourceFilter>(value, "source");

    /// <summary>Ver <see cref="ParsePaymentStatus"/>.</summary>
    public static QuotationStatusFilter? ParseQuotationStatus(string? value) =>
        Parse<QuotationStatusFilter>(value, "status");

    /// <summary>Ver <see cref="ParsePaymentStatus"/>.</summary>
    public static PriceChangeField? ParsePriceChangeField(string? value) =>
        Parse<PriceChangeField>(value, "field");

    private static bool TryParse<TEnum>(string? value, out TEnum parsed)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: false, out parsed) && Enum.IsDefined(parsed);

    private static TEnum? Parse<TEnum>(string? value, string field)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TryParse<TEnum>(value, out var parsed)
            ? parsed
            : throw new ReportingDomainException(
                "reporting.filter.invalid",
                $"The '{field}' filter is not one of the supported values.");
    }
}
