using System.Text.Json;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using static Modules.Projects.UnitTests.PreInvoicePdfSamples;

namespace Modules.Projects.UnitTests;

/// <summary>El cuerpo de la página pública de la prefactura (spec 2026-12-23, tarjeta 662): lo que ve el cliente y nada más (CA-4).</summary>
public sealed class PublicProjectPreInvoiceMapperTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TenantRegionalSettings Regional = new(
        "America/Bogota", TenantDateFormats.DayMonthYear, "COP", TenantNumberFormats.CommaDecimal);

    private static PublicProjectPreInvoiceDto Map(
        ProjectPreInvoiceDocumentSource source, string state = "Open", PublicProjectPreInvoiceResponseDto? response = null) =>
        PublicProjectPreInvoiceMapper.Map(source, Regional, "Acme", logoUrl: null, state, response);

    [Fact]
    public void AMilestoneIsOneLineWithItsTotals()
    {
        var dto = Map(Milestone());

        var document = dto.PreInvoice;
        Assert.Equal((7L, new DateOnly(2026, 12, 23)), (document.Number, document.IssuedOn));
        Assert.Equal(new PublicPreInvoiceLineDto(null, "Anticipo", null, null, null, 4_000_000m), Assert.Single(document.Lines));
        Assert.False(document.ShowsHours);
        Assert.Equal((3_000_000m, 1_000_000m), (document.Totals.TaxableBase!.Value, document.Totals.ExemptBase!.Value));
        Assert.Equal(new PublicPreInvoiceTaxDto(null, 570_000m), Assert.Single(document.Totals.Taxes));
        Assert.Equal((4_000_000m, 4_570_000m), (document.Totals.Subtotal, document.Totals.Total));
        Assert.Null(document.Totals.Gross);
        Assert.Null(document.Totals.Advance);
        Assert.Equal(new PublicPreInvoiceAccountDto("Bancolombia", "100-USD", "USD"), dto.BillingAccount);
        Assert.Equal(new PublicPreInvoicePartyDto("Verde Esencial S.A.S.", "NIT 900.123.456-1"), document.Customer);
        Assert.Equal(new PublicPreInvoiceRegionalDto("America/Bogota", "dd/MM/yyyy", "1.234,56"), dto.Regional);
    }

    [Fact]
    public void TheNoteOfTheChargeIsShown()
    {
        var withNote = Charge("OutOfScope", "Fuera del alcance cotizado", 142_500m, 142_500m, 0m, 27_075m, 169_575m) with
        {
            Note = "Filtro por sede",
        };

        var shown = Map(Hours([Line("Filtro", 90, 19, 142_500m)], withNote, [new ProjectChargeTaxDto(19, 142_500m, 27_075m)]));
        var without = Map(Milestone());

        Assert.Equal("Filtro por sede", shown.PreInvoice.Note);
        Assert.True(shown.PreInvoice.ShowsHours);
        Assert.Null(without.PreInvoice.Note);
    }

    [Fact]
    public void HoursTravelWithoutRateNorPerson()
    {
        var dto = Map(Hours(
            [Line("Talleres", 90, 19, 142_500m)],
            Charge("Executed", "Horas", 142_500m, 142_500m, 0m, 27_075m, 169_575m,
                from: new DateOnly(2026, 12, 1), to: new DateOnly(2026, 12, 20)),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075m)]));

        Assert.Equal(
            new PublicPreInvoiceLineDto(new DateOnly(2026, 12, 15), "WEB-4 Talleres", "Desarrollo", 90, 19, 142_500m),
            Assert.Single(dto.PreInvoice.Lines));
        Assert.True(dto.PreInvoice.ShowsHours);
        var json = JsonSerializer.Serialize(dto, Json);
        Assert.DoesNotContain("95000", json, StringComparison.Ordinal);
        Assert.DoesNotContain("95.000", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Laura Gómez", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAdvanceOnlySaysWhatWasDiscountedHere()
    {
        var source = HoursWithAdvance();
        var other = source with
        {
            Detail = source.Detail with
            {
                Advance = source.Detail.Advance! with { Received = 7_777_777m, Balance = 5_777_777m },
            },
        };

        var dto = Map(other);

        Assert.Equal(5_760_000m, dto.PreInvoice.Totals.Gross);
        Assert.Equal(new PublicPreInvoiceAdvanceDto(2_000_000m, 166_666.67m, 1_833_333.33m), dto.PreInvoice.Totals.Advance);
        Assert.Equal(3_760_000m, dto.PreInvoice.Totals.Subtotal);
        var json = JsonSerializer.Serialize(dto, Json);
        Assert.DoesNotContain("7777777", json, StringComparison.Ordinal);
        Assert.DoesNotContain("5777777", json, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheAgreedFieldsTravel()
    {
        var dto = Map(
            HoursWithAdvance(), "Accepted",
            new PublicProjectPreInvoiceResponseDto(new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero), "Ok"));

        using var document = JsonSerializer.SerializeToDocument(dto, Json);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        Collect(document.RootElement, string.Empty, names);
        string[] expected =
        [
            "billingAccount", "billingAccount.accountNumber", "billingAccount.bankName", "billingAccount.currency", "logoUrl",
            "preInvoice", "preInvoice.concept", "preInvoice.currency", "preInvoice.customer", "preInvoice.customer.identification",
            "preInvoice.customer.name", "preInvoice.issuedOn", "preInvoice.issuer", "preInvoice.issuer.identification",
            "preInvoice.issuer.name", "preInvoice.lines", "preInvoice.lines.date", "preInvoice.lines.description",
            "preInvoice.lines.minutes", "preInvoice.lines.role", "preInvoice.lines.taxPercentage", "preInvoice.lines.value",
            "preInvoice.note", "preInvoice.number", "preInvoice.periodFrom", "preInvoice.periodTo", "preInvoice.projectName", "preInvoice.showsHours",
            "preInvoice.totals", "preInvoice.totals.advance", "preInvoice.totals.advance.exempt",
            "preInvoice.totals.advance.taxable", "preInvoice.totals.advance.total", "preInvoice.totals.exemptBase",
            "preInvoice.totals.gross", "preInvoice.totals.subtotal", "preInvoice.totals.taxableBase", "preInvoice.totals.taxes",
            "preInvoice.totals.taxes.taxAmount", "preInvoice.totals.taxes.taxPercentage", "preInvoice.totals.total", "regional",
            "regional.dateFormat", "regional.numberFormat", "regional.timeZone", "response", "response.comment",
            "response.respondedAt", "state", "tenantName",
        ];
        Assert.Equal(expected, names);
    }

    private static void Collect(JsonElement element, string path, SortedSet<string> names)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Collect(item, path, names);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var name = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
                names.Add(name);
                Collect(property.Value, name, names);
            }
        }
    }
}
