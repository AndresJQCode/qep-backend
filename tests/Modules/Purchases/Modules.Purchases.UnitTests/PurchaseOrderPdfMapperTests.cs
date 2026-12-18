using Modules.Purchases.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>Lo que la plantilla del PDF recibe: textos ya formateados con el formato del tenant (D-5 para los confirmados).</summary>
public sealed class PurchaseOrderPdfMapperTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private static readonly PurchasesSupplierRef Supplier = new(
        PurchaseOrderTestData.SupplierId, "Textiles Andinos", "NIT", "900123456", true);

    private static TenantRegionalSettings Regional(string numberFormat = "1.234,56", string dateFormat = "dd/MM/yyyy") =>
        new("America/Bogota", dateFormat, "COP", numberFormat);

    private static PurchaseOrderLineDto Line(
        decimal quantity,
        decimal? unitCost,
        decimal? subtotal,
        decimal? confirmedQuantity = null,
        decimal? confirmedUnitCost = null,
        string lineStatus = "Pending",
        decimal? unitPriceWithTax = null,
        decimal? total = null) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "SKU-A",
            "Camiseta",
            quantity,
            confirmedQuantity,
            unitCost,
            confirmedUnitCost,
            19m,
            lineStatus,
            subtotal,
            UnitPriceWithTax: unitPriceWithTax,
            Total: total);

    private static PurchaseOrderDetailDto Detail(
        string currency,
        IReadOnlyList<PurchaseOrderLineDto> lines,
        PurchaseOrderTotalsDto? totals,
        string status = "Draft",
        DateTimeOffset? createdAt = null,
        IReadOnlyList<PurchaseOrderHistoryDto>? history = null) =>
        new(
            Guid.CreateVersion7(),
            "OC-0001",
            status,
            false,
            1,
            new PurchaseOrderSupplierDto(PurchaseOrderTestData.SupplierId, "Textiles Andinos", true),
            currency,
            "Entregar en bodega",
            new PurchaseOrderMemberDto(PurchaseOrderTestData.MemberId, "Ana Compras"),
            createdAt ?? PurchaseOrderTestData.Now,
            lines,
            totals,
            totals?.Total,
            history ?? [],
            [],
            ShowPrices: totals is not null);

    [Fact]
    public void MapFormatsMoneyWithTheTenantSeparatorsAndTheCurrencySymbol()
    {
        var cop = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m)),
            Supplier,
            "Mayorista S.A.S.",
            Regional(),
            Bogota);
        var usd = PurchaseOrderPdfMapper.Map(
            Detail("USD", [Line(1m, 10.5m, 10.5m)], new PurchaseOrderTotalsDto(10.5m, 2m, 12.5m)),
            Supplier,
            "Mayorista S.A.S.",
            Regional(),
            Bogota);

        Assert.Equal("$ 238", cop.Total);
        Assert.Equal(("$ 200", "$ 38"), (cop.Subtotal, cop.Tax));
        Assert.Equal("$ 100", Assert.Single(cop.Lines).UnitCost);
        Assert.Equal("US$ 12,50", usd.Total);
        Assert.Equal("US$ 10,50", Assert.Single(usd.Lines).UnitCost);
        Assert.Equal(
            ("Mayorista S.A.S.", "OC-0001", "17/11/2026", "Textiles Andinos", "NIT 900123456", "COP", "Entregar en bodega"),
            (cop.TenantName, cop.Number, cop.IssuedOn, cop.SupplierName, cop.SupplierIdentification, cop.Currency, cop.Notes));
    }

    // Tarjeta waUlhkg2 (owner, 2026-12-02): el PDF lo lee el proveedor, así que el tipo va con su rótulo y no con el código del cable.
    [Theory]
    [InlineData("NIT", "NIT 900123456")]
    [InlineData("CC", "CC 900123456")]
    [InlineData("CE", "CE 900123456")]
    [InlineData("PASAPORTE", "Pasaporte 900123456")]
    [InlineData("NIF", "NIF 900123456")]
    [InlineData("NIE", "NIE 900123456")]
    [InlineData("TAX_ID", "Identificación tributaria 900123456")]
    [InlineData("CED_FIS", "Cédula física 900123456")]
    [InlineData("DIMEX", "DIMEX 900123456")]
    [InlineData("CED_JUR", "Cédula jurídica 900123456")]
    [InlineData("NUEVO", "NUEVO 900123456")]
    [InlineData("", "900123456")]
    public void MapLabelsTheSupplierDocumentType(string type, string expected)
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m)),
            Supplier with { IdentificationType = type },
            "Mayorista S.A.S.",
            Regional(),
            Bogota);

        Assert.Equal(expected, document.SupplierIdentification);
    }

    [Fact]
    public void MapPrintsADashWhereAnOrderWithoutPricesHasNoAmount()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, null, null)], null),
            Supplier,
            "Mayorista S.A.S.",
            Regional(),
            Bogota);

        var line = Assert.Single(document.Lines);
        Assert.Equal(("2", "—", "—"), (line.Quantity, line.UnitCost, line.Subtotal));
        Assert.Equal("19 %", line.TaxRate);
        Assert.Equal(("—", "—", "—"), (document.Subtotal, document.Tax, document.Total));
        Assert.False(document.ShowsAmounts);
    }

    [Fact]
    public void MapKeepsShowingAmountsForAPricedOrder()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m)),
            Supplier,
            "Mayorista S.A.S.",
            Regional(),
            Bogota);

        Assert.True(document.ShowsAmounts);
    }

    [Fact]
    public void MapFormatsWithTheDotDecimalTenantAndFallsBackToColombiaWithoutSettings()
    {
        var dot = PurchaseOrderPdfMapper.Map(
            Detail("USD", [Line(1500m, 2.5m, 3750m)], new PurchaseOrderTotalsDto(3750m, 712.5m, 4462.5m)),
            Supplier,
            "Mayorista",
            Regional("1,234.56", "yyyy-MM-dd"),
            Bogota);
        var fallback = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(1500m, 2000m, 3_000_000m)], new PurchaseOrderTotalsDto(3_000_000m, 570_000m, 3_570_000m)),
            Supplier,
            "Mayorista",
            null,
            Bogota);

        Assert.Equal(("US$ 4,462.50", "2026-11-17", "1,500"), (dot.Total, dot.IssuedOn, Assert.Single(dot.Lines).Quantity));
        Assert.Equal(("$ 3.570.000", "17/11/2026"), (fallback.Total, fallback.IssuedOn));
    }

    // R6 / D-5: con lo confirmado, la línea muestra la cantidad y el costo confirmados y su producto como subtotal.
    [Fact]
    public void MapUsesConfirmedValuesWhenTheLineHasThem()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail(
                "COP",
                [Line(3m, 50m, 120m, confirmedQuantity: 2m, confirmedUnitCost: 60m, lineStatus: "Changed")],
                new PurchaseOrderTotalsDto(120m, 22.8m, 142.8m),
                "Confirmed"),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        var line = Assert.Single(document.Lines);
        Assert.Equal(("2", "$ 60", "$ 120"), (line.Quantity, line.UnitCost, line.Subtotal));
        Assert.Equal(("SKU-A", "Camiseta", "19 %"), (line.Code, line.Name, line.TaxRate));
        Assert.True(document.ShowsConfirmedValues);
    }

    // Spec 2026-12-17 R4: una línea vinculada se imprime como el pedido del mayorista: el unitario con IVA y el total de la
    // línea, así unitario × cantidad = importe impreso, y subtotal + IVA = total en los totales.
    [Fact]
    public void MapPrintsTheVatIncludedUnitPriceAndLineTotalForALinkedLine()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail(
                "USD",
                [
                    Line(7m, 8403.36m, 58823.53m, unitPriceWithTax: 10000m, total: 70000m),
                    Line(3m, 8403.35m, 25210.06m, unitPriceWithTax: 9999.99m, total: 29999.97m),
                ],
                new PurchaseOrderTotalsDto(84033.59m, 15966.38m, 99999.97m)),
            Supplier,
            "Distribuidor",
            Regional(),
            Bogota);

        Assert.True(document.PricesIncludeTax);
        Assert.Equal(
            [("7", "US$ 10.000,00", "US$ 70.000,00"), ("3", "US$ 9.999,99", "US$ 29.999,97")],
            document.Lines.Select(line => (line.Quantity, line.UnitCost, line.Subtotal)));
        Assert.Equal(("US$ 84.033,59", "US$ 15.966,38", "US$ 99.999,97"), (document.Subtotal, document.Tax, document.Total));
    }

    // Lo confirmado manda también en la línea vinculada: el unitario con IVA confirmado y su total.
    [Fact]
    public void MapPrintsTheConfirmedVatIncludedPriceOfALinkedLine()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail(
                "USD",
                [Line(3m, 8403.36m, 25210.06m, confirmedQuantity: 3m, confirmedUnitCost: 8403.35m, lineStatus: "Changed",
                    unitPriceWithTax: 9999.99m, total: 29999.97m)],
                new PurchaseOrderTotalsDto(25210.06m, 4789.91m, 29999.97m),
                "Confirmed"),
            Supplier,
            "Distribuidor",
            Regional(),
            Bogota);

        var line = Assert.Single(document.Lines);
        Assert.Equal(("3", "US$ 9.999,99", "US$ 29.999,97"), (line.Quantity, line.UnitCost, line.Subtotal));
        Assert.True(document.ShowsConfirmedValues);
    }

    // No objetivo del spec: la orden externa se imprime como antes (costo sin IVA y subtotal sin IVA).
    [Fact]
    public void MapKeepsTheCostWithoutTaxForAnExternalLine()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("USD", [Line(7m, 8403.36m, 58823.52m)], new PurchaseOrderTotalsDto(58823.52m, 11176.47m, 69999.99m)),
            Supplier,
            "Distribuidor",
            Regional(),
            Bogota);

        var line = Assert.Single(document.Lines);
        Assert.False(document.PricesIncludeTax);
        Assert.Equal(("US$ 8.403,36", "US$ 58.823,52"), (line.UnitCost, line.Subtotal));
    }

    [Theory]
    [InlineData("Draft", "Borrador")]
    [InlineData("Sent", "Enviada")]
    [InlineData("Confirmed", "Confirmada")]
    [InlineData("Received", "Recibida")]
    [InlineData("Cancelled", "Cancelada")]
    public void MapLabelsTheStatusInSpanish(string status, string label)
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m), status),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal(label, document.StatusLabel);
        Assert.False(document.ShowsConfirmedValues);
    }

    // R11: el PDF muestra la fecha de la orden, no la del día en que se descarga. En borrador, la del alta.
    [Fact]
    public void ADraftIsDatedByItsCreation()
    {
        var created = new DateTimeOffset(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m), "Draft", created,
                [new PurchaseOrderHistoryDto("Draft", created, "Ana Compras")]),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("03/10/2026", document.IssuedOn);
    }

    // R11: una vez enviada, la fecha es la del envío, también después de confirmar, recibir o cancelar.
    [Theory]
    [InlineData("Sent")]
    [InlineData("Confirmed")]
    [InlineData("Received")]
    [InlineData("Cancelled")]
    public void AnOrderSentIsDatedByTheSendTransition(string status)
    {
        var created = new DateTimeOffset(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);
        var sent = new DateTimeOffset(2026, 10, 8, 15, 0, 0, TimeSpan.Zero);
        var history = new List<PurchaseOrderHistoryDto>
        {
            new("Draft", created, "Ana Compras"),
            new("Sent", sent, "Ana Compras"),
        };
        if (status != "Sent")
        {
            history.Add(new PurchaseOrderHistoryDto(status, sent.AddDays(5), "Ana Compras"));
        }

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m), status, created, history),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("08/10/2026", document.IssuedOn);
    }

    // R11: una orden cancelada sin haberse enviado sigue con la fecha del alta.
    [Fact]
    public void AnOrderCancelledFromDraftKeepsItsCreationDate()
    {
        var created = new DateTimeOffset(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m), "Cancelled", created,
                [new("Draft", created, "Ana Compras"), new("Cancelled", created.AddDays(2), "Ana Compras")]),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("03/10/2026", document.IssuedOn);
    }

    // R11: el día es el del tenant. 02:00 UTC del 9 es todavía el 8 en Bogotá (UTC-5).
    [Fact]
    public void TheDateIsTheTenantsLocalDay()
    {
        var created = new DateTimeOffset(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);
        var sent = new DateTimeOffset(2026, 10, 9, 2, 0, 0, TimeSpan.Zero);

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m), "Sent", created,
                [new("Draft", created, "Ana Compras"), new("Sent", sent, "Ana Compras")]),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("08/10/2026", document.IssuedOn);
    }

    private static PurchaseOrderTotalsDto TotalsWithPhoto(bool vatSurplus = false) =>
        new(
            58823.53m, vatSurplus ? 0m : 11176.47m, vatSurplus ? 67226.89m : 80000.00m,
            FreightSubtotal: 8403.36m, FreightTax: vatSurplus ? 0m : 1596.64m, VatSurplus: vatSurplus,
            RetentionAmount: 1470.59m, NetTotal: vatSurplus ? 65756.30m : 78529.41m,
            Withholdings: [new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 58823.53m, 1470.59m)]);

    // Spec 2026-12-17 rama 1 (R7): el PDF trae el envío, el desglose de retenciones y el neto a pagar, ya formateados.
    [Fact]
    public void MapCarriesTheFreightTheWithholdingBreakdownAndTheNetTotal()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(7m, 8403.36m, 58823.53m, unitPriceWithTax: 10000m, total: 70000m)], TotalsWithPhoto()),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("$ 8.403", document.Freight);
        Assert.Equal("$ 1.597", document.FreightTax);
        Assert.Null(document.VatSurplusNote);
        Assert.Equal("$ 80.000", document.Total);
        var withholding = Assert.Single(document.Withholdings!);
        Assert.Equal(("Retefuente", "2,5 %", "$ 58.824", "$ 1.471"), (withholding.Name, withholding.Rate, withholding.Base, withholding.Amount));
        Assert.Equal("$ 1.471", document.RetentionTotal);
        Assert.Equal("$ 78.529", document.NetTotal);
    }

    // Spec 2026-12-18 R5: una orden externa (líneas con costo sin IVA) imprime el envío escrito a mano, el desglose y el neto como la
    // vinculada: 7 × 10.000 al 19 % + envío 10.000 con IVA 1.900 − Retefuente 1.750.
    [Fact]
    public void MapPrintsTheWrittenFreightAndWithholdingsOfAnExternalOrderLikeALinkedOne()
    {
        var totals = new PurchaseOrderTotalsDto(
            70000m, 13300m, 95200m, 10000m, 1900m, false, 1750m, 93450m,
            [new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70000m, 1750m)]);

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(7m, 10000m, 70000m)], totals), Supplier, "Compradora", Regional(), Bogota);

        Assert.Equal(("$ 10.000", "$ 1.900", "$ 95.200"), (document.Freight, document.FreightTax, document.Total));
        Assert.Null(document.VatSurplusNote);
        var withholding = Assert.Single(document.Withholdings!);
        Assert.Equal(("Retefuente", "2,5 %", "$ 70.000", "$ 1.750"), (withholding.Name, withholding.Rate, withholding.Base, withholding.Amount));
        Assert.Equal(("$ 1.750", "$ 93.450"), (document.RetentionTotal, document.NetTotal));
    }

    // La tasa guarda tres decimales (numeric(6,3)): un ReteICA del 0,966 % no puede imprimirse como 0,97 %, porque el monto
    // no cuadraría con el rótulo. Mismo formato que el PDF de cotización ("0.###").
    [Fact]
    public void MapPrintsTheWithholdingRateWithItsThreeDecimals()
    {
        var totals = TotalsWithPhoto() with
        {
            Withholdings = [new PurchaseOrderWithholdingDto("ReteICA", 0.966m, 58823.53m, 568.24m)],
        };

        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(7m, 8403.36m, 58823.53m, unitPriceWithTax: 10000m, total: 70000m)], totals),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("0,966 %", Assert.Single(document.Withholdings!).Rate);
    }

    // R4: con excedente el encabezado imprime IVA 0, la nota lo explica y no hay IVA del envío.
    [Fact]
    public void MapNotesTheVatSurplusAndPrintsNoFreightTax()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(7m, 8403.36m, 58823.53m, unitPriceWithTax: 10000m, total: 70000m)], TotalsWithPhoto(vatSurplus: true)),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Equal("$ 0", document.Tax);
        Assert.Null(document.FreightTax);
        Assert.NotNull(document.VatSurplusNote);
        Assert.Equal("$ 67.227", document.Total);
        Assert.Equal("$ 65.756", document.NetTotal);
    }

    // R6: sin foto (orden vieja o externa) el documento sale como hoy: nada de envío, retenciones ni neto.
    [Fact]
    public void MapLeavesFreightAndWithholdingsOutWithoutThePhoto()
    {
        var document = PurchaseOrderPdfMapper.Map(
            Detail("COP", [Line(2m, 100m, 200m)], new PurchaseOrderTotalsDto(200m, 38m, 238m)),
            Supplier,
            "Mayorista",
            Regional(),
            Bogota);

        Assert.Null(document.Freight);
        Assert.Null(document.FreightTax);
        Assert.Null(document.VatSurplusNote);
        Assert.Null(document.Withholdings);
        Assert.Null(document.RetentionTotal);
        Assert.Null(document.NetTotal);
    }
}
