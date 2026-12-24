using System.Globalization;
using System.Text.Json;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;

namespace Modules.Siigo.UnitTests;

/// <summary>
/// POB959 (2026-11-25): cuándo un <c>invalid_total_payments</c> se puede corregir en la petición (diferencia de redondeo de hasta un peso)
/// y cuándo no. Quién usa la petición ajustada (una vez, con otra clave, nunca con un envío sin respuesta) lo decide Facturación
/// electrónica (<c>IssueInvoiceHandlerTests</c>).
/// </summary>
public sealed class SiigoPaymentRoundingTests
{
    private static string Payments(params decimal[] values) =>
        JsonSerializer.Serialize(new
        {
            observations = "Pedido POB893",
            payments = values.Select(value => new { id = 11719, value }),
        });

    private static decimal[] PaymentValues(string requestJson)
    {
        using var json = JsonDocument.Parse(requestJson);
        return [.. json.RootElement.GetProperty("payments").EnumerateArray().Select(payment => payment.GetProperty("value").GetDecimal())];
    }

    private static SiigoInvoiceOutcome.Rejected Mismatch(decimal expected) =>
        new([new SiigoError("invalid_total_payments", "message")], expected);

    [Fact]
    public void OnlyTheLastPaymentAbsorbsTheDifference()
    {
        var adjusted = SiigoPaymentRounding.Adjust(Payments(30_000_000m, 11_290_811.07m), Mismatch(41_290_811.09m));

        Assert.NotNull(adjusted);
        Assert.Equal([30_000_000m, 11_290_811.09m], PaymentValues(adjusted));
        Assert.Contains("\"observations\":\"Pedido POB893\"", adjusted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("38519157.60")]
    [InlineData("38519159.62")]
    [InlineData("38519158.61")]
    [InlineData("38519158.605")]
    public void ADifferenceThatIsNotRoundingIsNotAdjusted(string total) =>
        Assert.Null(SiigoPaymentRounding.Adjust(Payments(38_519_158.61m), Mismatch(decimal.Parse(total, CultureInfo.InvariantCulture))));

    [Fact]
    public void APaymentThatWouldEndAtZeroIsNotAdjusted() =>
        Assert.Null(SiigoPaymentRounding.Adjust(Payments(100m, 0.50m), Mismatch(100m)));

    [Fact]
    public void AMismatchAlongWithAnotherErrorIsNotAdjusted() =>
        Assert.Null(SiigoPaymentRounding.Adjust(
            Payments(100.01m),
            new SiigoInvoiceOutcome.Rejected(
                [new SiigoError("invalid_total_payments", "message"), new SiigoError("invalid_reference", "message")], 100m)));
}
