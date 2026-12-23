using Modules.Reporting.Domain;

namespace Modules.Reporting.UnitTests;

/// <summary>
/// El parseo de los filtros que llegan por query string. Un valor que no se reconoce falla en vez
/// de caer en un default: elegir un estado en silencio le cambia el reporte a quien lo pidió sin
/// que se entere.
/// </summary>
public sealed class ReportFilterParserTests
{
    [Theory]
    [InlineData("Draft", QuotationStatusFilter.Draft)]
    [InlineData("Sent", QuotationStatusFilter.Sent)]
    [InlineData("Expired", QuotationStatusFilter.Expired)]
    [InlineData("Voided", QuotationStatusFilter.Voided)]
    [InlineData("Converted", QuotationStatusFilter.Converted)]
    [InlineData("Approved", QuotationStatusFilter.Approved)]
    public void ParsesTheSixQuotationStatuses(string value, QuotationStatusFilter expected) =>
        Assert.Equal(expected, ReportFilterParser.ParseQuotationStatus(value));

    /// <summary>
    /// `Approved` vuelve a ser un estado de cotización (spec 2026-12-15, Proyectos): es el de la cotización de proyecto que el cliente
    /// aprobó, y lo escribirá la rebanada 5. Un valor que no es de la lista sigue siendo un error y no un filtro vacío.
    ///
    /// Esta prueba existe porque el enum del filtro se redeclara acá en vez de referenciar
    /// `QuotationStatus` —el dominio de un módulo no referencia el de otro—, así que el
    /// compilador no puede avisar cuando los dos se desalinean. Ya se desalinearon una vez: el
    /// módulo nació con los cinco estados y una rama paralela bajó el quinto.
    /// </summary>
    [Fact]
    public void AStatusThatDoesNotExistIsRejected() =>
        Assert.Throws<ReportingDomainException>(
            () => ReportFilterParser.ParseQuotationStatus("Other"));

    [Fact]
    public void AnAbsentFilterParsesToNull() =>
        Assert.Null(ReportFilterParser.ParseQuotationStatus(null));

    [Fact]
    public void AnEmptyFilterParsesToNull() =>
        Assert.Null(ReportFilterParser.ParseQuotationStatus("   "));

    /// <summary>La comparación es sensible a mayúsculas: los valores del contrato viajan en
    /// PascalCase, que es como los serializa el resto de la API.</summary>
    [Theory]
    [InlineData("sent")]
    [InlineData("SENT")]
    [InlineData("Enviada")]
    [InlineData("NotAStatus")]
    public void AnUnknownQuotationStatusFails(string value) =>
        Assert.Throws<ReportingDomainException>(
            () => ReportFilterParser.ParseQuotationStatus(value));

    /// <summary>El estado de pago de un pedido es un enum distinto: bajar `Approved` de las
    /// cotizaciones no lo tocó. Spec 2026-11-10 §3.2 le sumó «Por verificar».</summary>
    [Theory]
    [InlineData("FullPaymentReceived", OrderPaymentStatusFilter.FullPaymentReceived)]
    [InlineData("PartialPaymentReceived", OrderPaymentStatusFilter.PartialPaymentReceived)]
    [InlineData("PaymentPending", OrderPaymentStatusFilter.PaymentPending)]
    [InlineData("PendingVerification", OrderPaymentStatusFilter.PendingVerification)]
    public void ParsesTheFourPaymentStatuses(string value, OrderPaymentStatusFilter expected) =>
        Assert.Equal(expected, ReportFilterParser.ParsePaymentStatus(value));

    [Fact]
    public void PendingVerificationIsAValidPaymentFilter()
    {
        Assert.True(ReportFilterParser.TryParsePaymentStatus("PendingVerification", out var parsed));
        Assert.Equal(OrderPaymentStatusFilter.PendingVerification, parsed);
    }

    [Theory]
    [InlineData("PriceBase", PriceChangeField.PriceBase)]
    [InlineData("ScaleDiscount", PriceChangeField.ScaleDiscount)]
    public void ParsesTheTwoPriceChangeFields(string value, PriceChangeField expected) =>
        Assert.Equal(expected, ReportFilterParser.ParsePriceChangeField(value));

    /// <summary>Los cuatro orígenes del reporte de pedidos: los tres de <c>OrderSource</c> más
    /// <c>Pos</c>, que es una venta de mostrador y no un pedido (spec 2026-10-23 §2).</summary>
    [Theory]
    [InlineData("Quotation", OrderSourceFilter.Quotation)]
    [InlineData("Manual", OrderSourceFilter.Manual)]
    [InlineData("Shopify", OrderSourceFilter.Shopify)]
    [InlineData("Pos", OrderSourceFilter.Pos)]
    public void ParsesEveryOrderSource(string value, OrderSourceFilter expected)
    {
        Assert.True(ReportFilterParser.TryParseSource(value, out var parsed));
        Assert.Equal(expected, parsed);
        Assert.Equal(expected, ReportFilterParser.ParseSource(value));
    }

    [Theory]
    [InlineData("pos")]
    [InlineData("Telegram")]
    public void RejectsAnUnknownOrLowercaseSource(string value)
    {
        Assert.False(ReportFilterParser.TryParseSource(value, out _));
        var error = Assert.Throws<ReportingDomainException>(() => ReportFilterParser.ParseSource(value));
        Assert.Equal("reporting.filter.invalid", error.Code);
    }

    [Fact]
    public void BlankSourceIsNoFilter() =>
        Assert.Null(ReportFilterParser.ParseSource("  "));

    [Theory]
    [InlineData("PriceBaseUsd")]
    [InlineData("PriceBaseCop")]
    public void TheRetiredPerCurrencyFieldsAreNoLongerValid(string value) =>
        Assert.False(ReportFilterParser.TryParsePriceChangeField(value, out _));

    // El orden del enum es el de bySource en el resumen: un origen nuevo va al final (Store después de Pos, Wholesale
    // después de Store, Project después de Wholesale).
    [Fact]
    public void ProjectIsTheLastSourceAfterWholesale()
    {
        var sources = Enum.GetValues<OrderSourceFilter>();

        Assert.Equal(
            (OrderSourceFilter.Store, OrderSourceFilter.Wholesale, OrderSourceFilter.Project),
            (sources[^3], sources[^2], sources[^1]));
    }

    [Fact]
    public void ProjectParsesAsASource()
    {
        Assert.True(ReportFilterParser.TryParseSource("Project", out var parsed));
        Assert.Equal(OrderSourceFilter.Project, parsed);
        Assert.False(ReportFilterParser.TryParseSource("project", out _));
    }

    [Fact]
    public void WholesaleParsesAsASource()
    {
        Assert.True(ReportFilterParser.TryParseSource("Wholesale", out var parsed));
        Assert.Equal(OrderSourceFilter.Wholesale, parsed);
    }
}
