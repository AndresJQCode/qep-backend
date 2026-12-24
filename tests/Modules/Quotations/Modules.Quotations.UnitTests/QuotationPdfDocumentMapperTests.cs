using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El PDF se arma desde la **misma** respuesta que dibuja la pantalla, no desde el agregado.
/// Asi no pueden divergir: si la pantalla muestra un nombre de producto o una razon social, el
/// documento que recibe el cliente muestra lo mismo, resuelto por el mismo composer.
///
/// Lo que este mapeo decide es la forma de lo que el documento imprime: contacto y ubicacion en
/// una linea cada uno, y sobre todo **los importes por linea**, que son los que el cliente
/// comprueba a mano con una calculadora.
///
/// La fixture no es inventada: son las dos lineas de una cotizacion real de un mayorista, con
/// sus totales verificados contra el PDF que el cliente recibio.
/// </summary>
public sealed class QuotationPdfDocumentMapperTests
{
    // El calendario del tenant en Bogotá. El instante no importa para el mapeo: sólo el huso.
    private static readonly TenantCalendar Calendar = new(
        new DateTimeOffset(2027, 1, 1, 4, 0, 0, TimeSpan.Zero),
        TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"));

    // Las mismas opciones con las que QCodePdfRenderer serializa `data`.
    private static readonly System.Text.Json.JsonSerializerOptions PayloadFormat = new(System.Text.Json.JsonSerializerDefaults.Web);

    private static QuotationPdfDocument Map(QuotationResponse quotation, QuotationPdfLogo? logo = null) =>
        QuotationPdfDocumentMapper.From(quotation, Calendar, logo);

    // Spec: the "$ " literal and the sin-decimales list leave the template; the mapper sends what
    // the catalogue says for the quotation currency.
    [Theory]
    [InlineData("COP", "$", 0)]
    [InlineData("USD", "US$", 2)]
    [InlineData("EUR", "€", 2)]
    public void MapsTheCurrencySymbolAndDecimalsFromTheCatalogue(string currency, string symbol, int decimals)
    {
        var document = Map(Response() with { Currency = currency });

        Assert.Equal((currency, symbol, decimals), (document.Currency, document.Symbol, document.Decimals));
    }

    // Spec 2026-10-23 D-R1: los separadores salen del formato numérico del tenant; sin formato o con
    // uno desconocido, los colombianos.
    [Theory]
    [InlineData("1.234,56", ".", ",")]
    [InlineData("1,234.56", ",", ".")]
    [InlineData(null, ".", ",")]
    [InlineData("x", ".", ",")]
    public void MapsTheSeparatorsOfTheTenantNumberFormat(string? numberFormat, string thousands, string decimals)
    {
        var document = QuotationPdfDocumentMapper.From(Response(), Calendar, logo: null, numberFormat);

        Assert.Equal((thousands, decimals), (document.ThousandsSeparator, document.DecimalSeparator));
    }

    // Spec 2026-09-17, punto 7: creada el 31 de diciembre a las 23:00 en Bogotá —1 de enero en UTC—,
    // el documento dice que se emitió el 31 de diciembre de 2026. La fecha viaja sin hora.
    [Fact]
    public void TheIssueDateIsTheTenantsLocalDate()
    {
        var document = Map(Response() with { CreatedAt = new DateTimeOffset(2027, 1, 1, 4, 0, 0, TimeSpan.Zero) });

        Assert.Equal(new DateOnly(2026, 12, 31), document.IssuedOn);
    }

    [Fact]
    public void MapsTheHeaderAndTheTotals()
    {
        var document = Map(Response());

        Assert.Equal("QUO-2026-0042", document.QuotationNumber);
        Assert.Equal(new DateOnly(2026, 9, 30), document.ValidUntil);
        Assert.Equal("COP", document.Currency);
        Assert.Equal(1290857.15m, document.Subtotal);
        Assert.Equal(245262.85m, document.TaxAmount);
        Assert.Equal(1536120m, document.Total);
    }

    // La retencion en la fuente la calcula el dominio (Quotation.RecalculateTotals) y viaja en la
    // respuesta desde entonces, pero el documento no la imprimia: un cliente con retencion leia
    // un total que no es lo que iba a pagar en efectivo.
    [Fact]
    public void MapsTheRetentionSnapshotAndTheNetTotal()
    {
        var response = Response() with { RetentionAmount = 32271.43m, NetTotal = 1503848.57m };

        var document = Map(response);

        Assert.Equal(32271.43m, document.RetentionAmount);
        Assert.Equal(1503848.57m, document.NetTotal);
    }

    // Spec 2026-11-18 §4.4: con dos tasas del mismo nombre y porcentaje (una por alcance), el rótulo dice a qué líneas
    // aplica; una sin alcance (All) sale como siempre.
    [Fact]
    public void AScopedWithholdingSaysWhichLinesItCovers()
    {
        var response = Response() with
        {
            Withholdings =
            [
                WithholdingRow("Retefuente 2,5 %", "Retefuente", 7_500m) with { AppliesTo = "Goods" },
                WithholdingRow("Retefuente 2,5 %", "Retefuente", 2_500m) with { AppliesTo = "Services" },
                WithholdingRow("ReteICA Bogotá", "ReteICA", 2_898m, 0.966m),
            ],
        };

        var document = Map(response);

        Assert.Equal(
            ["Retefuente 2,5 % (bienes)", "Retefuente 2,5 % (servicios)", "ReteICA Bogotá"],
            document.Withholdings.Select(withholding => withholding.Name));
    }

    // Spec impuestos por tipo §9.3 (F-1): una fila por retención que aplicó, rotulada con el nombre de la tasa; el
    // JSON que recibe Typst trae `withholdings: [{ name, amount, percentageLabel }]` (spec ReteICA por empresa §7.9).
    [Fact]
    public void PdfHasOneRowPerAppliedWithholdingWithTheRateName()
    {
        var response = Response() with
        {
            RetentionAmount = 10_398m,
            Withholdings =
            [
                WithholdingRow("Retefuente 2,5 %", "Retefuente", 7_500m),
                WithholdingRow("ReteICA Bogotá", "ReteICA", 2_898m, 0.966m),
            ],
        };

        var document = Map(response);

        Assert.Equal(
            new[]
            {
                new QuotationPdfWithholding("Retefuente 2,5 %", 7_500m, "2,5 %"),
                new QuotationPdfWithholding("ReteICA Bogotá", 2_898m, "0,966 %"),
            },
            document.Withholdings);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(document, PayloadFormat).GetProperty("withholdings");
        Assert.Equal("Retefuente 2,5 %", json[0].GetProperty("name").GetString());
        Assert.Equal(7_500m, json[0].GetProperty("amount").GetDecimal());
        Assert.Equal("2,5 %", json[0].GetProperty("percentageLabel").GetString());
        Assert.Equal("ReteICA Bogotá", json[1].GetProperty("name").GetString());
        Assert.Equal(3, json[0].EnumerateObject().Count());
    }

    // Spec ReteICA por empresa §7.9 (R13): el porcentaje efectivo de cada retención, con el separador del tenant, hasta tres
    // decimales y sin ceros de sobra.
    [Theory]
    [InlineData(null, "0,966 %")]
    [InlineData(Modules.Tenancy.Domain.TenantNumberFormats.CommaDecimal, "0,966 %")]
    [InlineData(Modules.Tenancy.Domain.TenantNumberFormats.DotDecimal, "0.966 %")]
    public void PercentageLabelUsesTheTenantSeparator(string? numberFormat, string expected)
    {
        var response = Response() with { Withholdings = [WithholdingRow("ReteICA Bogotá", "ReteICA", 966m, 0.966m)] };

        var document = QuotationPdfDocumentMapper.From(response, Calendar, logo: null, numberFormat);

        Assert.Equal(expected, Assert.Single(document.Withholdings).PercentageLabel);
    }

    [Fact]
    public void PercentageLabelHasNoTrailingZeros()
    {
        var response = Response() with
        {
            Withholdings = [WithholdingRow("Retefuente 2,5 %", "Retefuente", 2_500m, 2.5m), WithholdingRow("Retefuente 4 %", "Retefuente", 4_000m, 4m)],
        };

        Assert.Equal<string>(["2,5 %", "4 %"], Map(response).Withholdings.Select(row => row.PercentageLabel).ToArray());
    }

    // El cliente comprueba el monto con el porcentaje efectivo: el del catálogo de una tasa editada no se imprime.
    [Fact]
    public void EditedPercentageWinsOverCatalog()
    {
        var response = Response() with
        {
            Withholdings = [WithholdingRow("ReteICA Bogotá", "ReteICA", 800m, 0.8m, catalog: 0.966m)],
        };

        Assert.Equal("0,8 %", Assert.Single(Map(response).Withholdings).PercentageLabel);
    }

    [Fact]
    public void PdfWithoutWithholdingsHasNoRetentionRow()
    {
        var document = Map(Response());

        Assert.Empty(document.Withholdings);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(document, PayloadFormat).GetProperty("withholdings");
        Assert.Equal(System.Text.Json.JsonValueKind.Array, json.ValueKind);
        Assert.Equal(0, json.GetArrayLength());
    }

    internal static WithholdingResponse WithholdingRow(
        string name, string type, decimal amount, decimal percentage = 2.5m, decimal? catalog = null) =>
        new(
            Guid.CreateVersion7(), name, type, "CO", percentage, null, null, null, 300_000m, amount,
            catalog ?? percentage, catalog is not null && catalog != percentage, null);

    // Sin esta bandera el documento tiene un IVA en cero que no explica por que: el lector no
    // puede distinguir "productos exentos" de "error de calculo".
    [Fact]
    public void MapsTheVatSurplusFlagSoTheZeroTaxCanExplainItself()
    {
        var response = Response() with { CustomerVatSurplus = true, TaxAmount = 0m };

        var document = Map(response);

        Assert.True(document.CustomerVatSurplus);
    }

    [Fact]
    public void MapsEachLineWithItsResolvedProductName()
    {
        var document = Map(Response());

        Assert.Equal(2, document.Items.Count);
        Assert.Equal("BRONCEADOR RITUAL DEL SOL", document.Items[0].ProductName);
        Assert.Equal(12m, document.Items[0].Quantity);
        Assert.Equal(35900m, document.Items[0].UnitPrice);
    }

    // Spec 2026-10-20 variantes §7: el PDF imprime el nombre visible de la variante, sin plantilla nueva. La
    // respuesta ya lo trae en `ProductName` (lo resuelve QuotationItemProductLabel), y el mapeo lo pasa tal
    // cual al campo `productName` del documento: sin recortarlo, sin cortarlo en producto y variante.
    [Fact]
    public void PdfLineShowsTheVisibleNameOfTheVariant()
    {
        var response = Response();
        var first = response.Items.First() with { ProductName = "Camiseta – M / Rojo" };

        var document = Map(response with { Items = [first, .. response.Items.Skip(1)] });

        Assert.Equal("Camiseta – M / Rojo", document.Items[0].ProductName);
        Assert.Equal("COMBO JALEA REAL 3", document.Items[1].ProductName);
        using var payload = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(document, PayloadFormat));
        Assert.Equal(
            "Camiseta – M / Rojo",
            payload.RootElement.GetProperty("items")[0].GetProperty("productName").GetString());
    }

    /// <summary>
    /// El invariante que hace honesto al documento. El precio del producto viene **con IVA
    /// adentro** (QuotationItem.Apply), pero `QuotationItemResponse.Subtotal` es la base **sin**
    /// IVA. Imprimir esa base al lado del unitario dejaba una linea que no multiplica: 12 x
    /// 35.900 no da 307.714. El cliente lo comprueba con la calculadora y el documento se
    /// contradice a si mismo.
    /// </summary>
    [Fact]
    public void TheDiscountedUnitPriceTimesTheQuantityIsExactlyTheLineTotal()
    {
        var document = Map(Response());

        foreach (var line in document.Items)
        {
            Assert.Equal(line.LineTotal, line.DiscountedUnitPrice * line.Quantity);
        }
    }

    [Fact]
    public void TheLineTotalIsTheSubtotalPlusTheTaxWithTheTaxStillInside()
    {
        var document = Map(Response());

        // 12 x 35.900 = 430.800, menos 15% = 366.180. Con el IVA adentro, que es como se cobra.
        Assert.Equal(30515m, document.Items[0].DiscountedUnitPrice);
        Assert.Equal(366180m, document.Items[0].LineTotal);
        Assert.Equal(97495m, document.Items[1].DiscountedUnitPrice);
        Assert.Equal(1169940m, document.Items[1].LineTotal);
    }

    // Spec 2026-11-23: el descuento de línea es sin IVA, así que ya no se resta del bruto con IVA. El total
    // de línea es lo que la línea cobra, Subtotal + TaxAmount, cualquiera sea el descuento.
    [Fact]
    public void TheLineTotalDoesNotDependOnTheDiscount()
    {
        var response = Response();
        var first = response.Items.First() with { DiscountAmount = 1m };

        var document = Map(response with { Items = [first, .. response.Items.Skip(1)] });

        Assert.Equal(366180m, document.Items[0].LineTotal);
        Assert.Equal(first.Subtotal + first.TaxAmount, document.Items[0].LineTotal);
    }

    // Lo que el mayorista gana si revende a valor publico: la suma de los descuentos de linea.
    // Es el mismo numero que el encabezado ya trae como DiscountAmount, no uno nuevo.
    [Fact]
    public void TheDocumentDiscountIsTheBuyerMargin()
    {
        var document = Map(Response());

        Assert.Equal(227798.32m, document.DiscountAmount);
    }

    [Fact]
    public void JoinsPhoneAndEmailInASingleContactLine()
    {
        var document = Map(Response());

        Assert.Equal("3001234567 · compras@ejemplo.co", document.CustomerContact);
    }

    // Un cliente sin correo no imprime el separador colgando.
    [Fact]
    public void OmitsTheSeparatorWhenTheCustomerHasNoEmail()
    {
        var client = Client() with { Email = null };

        var document = Map(Response() with { Client = client });

        Assert.Equal("3001234567", document.CustomerContact);
    }

    [Fact]
    public void JoinsAddressAndCityInASingleLocationLine()
    {
        var document = Map(Response());

        Assert.Equal("Calle 100 #15-20, Bogotá", document.CustomerLocation);
    }

    // D6: la ficha "Asesor" presenta a la persona por su nombre, que es lo que el cliente espera
    // leer en un documento comercial.
    [Fact]
    public void TheAdvisorLabelPrefersTheName()
    {
        var document = Map(Response() with { AdvisorName = "Ana Pérez" });

        Assert.Equal("Ana Pérez", document.AdvisorLabel);
    }

    // El PDF sale de la empresa: sin nombre no se imprime el correo del asesor (decisión del owner, 2026-12-13).
    [Fact]
    public void TheAdvisorLabelIsEmptyWhenTheAdvisorHasNoNameEvenWithAnEmail()
    {
        var document = Map(Response() with { AdvisorName = null, AdvisorEmail = "ana@qep.co" });

        Assert.Equal(string.Empty, document.AdvisorLabel);
    }

    // Sin ninguno de los dos queda vacío, y quotation.typ ya sabe resolver el vacío.
    [Fact]
    public void TheAdvisorLabelIsEmptyWithoutNameOrEmail()
    {
        var document = Map(
            Response() with { AdvisorName = null, AdvisorEmail = null });

        Assert.Equal(string.Empty, document.AdvisorLabel);
    }

    // `ClientId` es una referencia blanda entre modulos: una cotizacion cuyo cliente se borro
    // tiene que poder exportarse igual, y no reventar al armar el documento.
    [Fact]
    public void SurvivesAQuotationWhoseCustomerNoLongerExists()
    {
        var document = Map(Response() with { Client = null });

        Assert.Equal(string.Empty, document.CustomerName);
        Assert.Equal(string.Empty, document.CustomerContact);
    }

    // Sin datos propios, cada parte dice "los del cliente" en vez de repetir el bloque Cliente.
    [Fact]
    public void PartiesWithoutTheirOwnDataFallBackToTheCustomer()
    {
        var document = Map(Response());

        Assert.True(document.Billing.SameAsCustomer);
        Assert.True(document.Shipping.SameAsCustomer);
        Assert.False(document.IsStorePickup);
    }

    // Recoger en tienda no es "los mismos datos del cliente": eso se lee como "se entrega en la
    // direccion del cliente", que es justo lo que no va a pasar. La entrega deja de ser la del
    // cliente y el documento lo dice con su propia bandera.
    [Fact]
    public void AStorePickupQuotationDoesNotFallBackToTheCustomerAddress()
    {
        var document = Map(Response() with { IsStorePickup = true });

        Assert.True(document.IsStorePickup);
        Assert.False(document.Shipping.SameAsCustomer);
        Assert.Equal(string.Empty, document.Shipping.Location);
        Assert.True(document.Billing.SameAsCustomer);
    }

    // Consumidor final tiene nombre y NIT fijos y nada mas: ni contacto ni direccion, que en la
    // parte ausente se heredarian del cliente real y dirian a quien se le vende, no a quien se le
    // factura.
    [Fact]
    public void AFinalConsumerQuotationBillsToTheFixedNameAndTaxId()
    {
        var document = Map(Response() with
        {
            BillsToFinalConsumer = true,
            FinalConsumer = new FinalConsumerResponse("Consumidor final", "222222222222", false),
        });

        Assert.False(document.Billing.SameAsCustomer);
        Assert.Equal("Consumidor final", document.Billing.Name);
        Assert.Equal("222222222222", document.Billing.TaxId);
        Assert.Equal(string.Empty, document.Billing.Contact);
        Assert.Equal(string.Empty, document.Billing.Location);
        Assert.True(document.Shipping.SameAsCustomer);
    }

    // Spec 2026-12-12 B2: en España el consumidor final no tiene documento y el PDF se rotula «Factura simplificada».
    [Fact]
    public void ASpanishFinalConsumerPrintsSimplifiedInvoiceWithoutTaxId()
    {
        var document = Map(Response() with
        {
            BillsToFinalConsumer = true,
            FinalConsumer = new FinalConsumerResponse("Consumidor final", null, true),
        });

        Assert.Equal("Consumidor final", document.Billing.Name);
        Assert.Equal(string.Empty, document.Billing.TaxId);
        Assert.Equal("Factura simplificada", document.Billing.DocumentNote);
    }

    [Fact]
    public void AColombianFinalConsumerKeepsTheGenericNit()
    {
        var document = Map(Response() with
        {
            BillsToFinalConsumer = true,
            FinalConsumer = new FinalConsumerResponse("Consumidor final", "222222222222", false),
        });

        Assert.Equal("222222222222", document.Billing.TaxId);
        Assert.Equal(string.Empty, document.Billing.DocumentNote);
    }

    // Facturar a otra persona imprime su documento debajo del nombre, igual que el NIT de
    // consumidor final: sin él la factura no dice a quién identifica.
    [Fact]
    public void ABillingPartyWithItsOwnDataPrintsItsIdentificationNumber()
    {
        var party = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Billing", "Sede administrativa", "1020304050", null, null,
            "Carrera 7", null, null);

        var document = Map(Response() with { Parties = [party] });

        Assert.Equal("Sede administrativa", document.Billing.Name);
        Assert.Equal("1020304050", document.Billing.TaxId);
    }

    // Una parte guardada antes de que existiera el número no tiene qué imprimir: vacío, que la
    // plantilla lee como "no imprimir".
    [Fact]
    public void ALegacyBillingPartyWithoutIdentificationHasNoTaxId()
    {
        var party = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Billing", "Sede administrativa", null, null, null,
            "Carrera 7", null, null);

        var document = Map(Response() with { Parties = [party] });

        Assert.Equal(string.Empty, document.Billing.TaxId);
    }

    // Task 1B de la tienda publica: fuera de Colombia la parte no tiene ciudad de DIVIPOLA, asi que la ciudad
    // escrita y el pais se imprimen tras la direccion. Una parte colombiana sigue imprimiendo solo la direccion.
    [Fact]
    public void ThePdfPrintsTheForeignCity()
    {
        var foreign = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Shipping", "Bodega Madrid", null, null, null,
            "Calle Mayor 1", null, null, Country: "ES", CityName: "Madrid");
        var colombian = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Billing", "Sede", null, null, null,
            "Carrera 7", Guid.CreateVersion7(), Guid.CreateVersion7(), Country: "CO");

        var document = Map(Response() with { Parties = [foreign, colombian] });

        Assert.Equal("Calle Mayor 1, Madrid, ES", document.Shipping.Location);
        Assert.Equal("Carrera 7", document.Billing.Location);
    }

    // Spec 2026-11-24: el código postal va después de la dirección, en Colombia y fuera.
    [Theory]
    [InlineData("CO", null, "Zona Franca, 050021", "Zona Franca")]
    [InlineData("ES", "Madrid", "Zona Franca, 050021, Madrid, ES", "Zona Franca, Madrid, ES")]
    public void TheShippingLocationPrintsThePostalCodeAfterTheAddress(
        string country, string? cityName, string expected, string withoutIt)
    {
        var party = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Shipping", "Bodega", null, null, null,
            "Zona Franca", null, null, Country: country, CityName: cityName, PostalCode: "050021");

        Assert.Equal(expected, Map(Response() with { Parties = [party] }).Shipping.Location);
        Assert.Equal(withoutIt, Map(Response() with { Parties = [party with { PostalCode = null }] }).Shipping.Location);
    }

    // Sin dirección no queda un separador colgando.
    [Fact]
    public void APostalCodeWithoutAnAddressPrintsAlone()
    {
        var party = new QuotationPartyResponse(
            Guid.CreateVersion7(), "Shipping", "Bodega", null, null, null,
            null, null, null, Country: "CO", PostalCode: "050021");

        Assert.Equal("050021", Map(Response() with { Parties = [party] }).Shipping.Location);
    }

    [Fact]
    public void MapsTheShippingFields()
    {
        var response = Response() with
        {
            Shipping = new ShippingResponse(
                false, new ShippingCarrierResponse(Guid.CreateVersion7(), "Servientrega"), "Charged",
                15000m, 19, 12605.04m, 2394.96m),
            FreightSubtotal = 12605.04m,
            FreightTaxAmount = 2394.96m,
            PaymentMode = "CashOnDelivery",
        };

        var document = Map(response);

        Assert.Equal("Servientrega", document.CarrierName);
        Assert.Equal("Charged", document.FreightChargeMode);
        Assert.Equal(15000m, document.FreightAmount);
        Assert.Equal(19, document.FreightTaxPercentage);
        Assert.Equal(12605.04m, document.FreightSubtotal);
        Assert.Equal(2394.96m, document.FreightTaxAmount);
        Assert.True(document.CashOnDelivery);
    }

    [Fact]
    public void MapsNoShippingAsNullsAndZeros()
    {
        var document = Map(Response());

        Assert.Null(document.CarrierName);
        Assert.Null(document.FreightChargeMode);
        Assert.Equal(0m, document.FreightAmount);
        Assert.Equal(0, document.FreightTaxPercentage);
        Assert.Equal(0m, document.FreightSubtotal);
        Assert.Equal(0m, document.FreightTaxAmount);
        Assert.False(document.CashOnDelivery);
    }

    [Fact]
    public void MapsTheLogoWhenPresent()
    {
        var logo = new QuotationPdfLogo("logo.png", [0x89, 0x50, 0x4E, 0x47]);

        var document = Map(Response(), logo);

        Assert.Same(logo, document.Logo);
    }

    [Fact]
    public void MapsNoLogoAsNull()
    {
        var document = Map(Response());

        Assert.Null(document.Logo);
    }

    private static QuotationClientResponse Client() => new(
        Guid.CreateVersion7(),
        "CUC-0042",
        "Comercializadora del Norte S.A.S.",
        "3001234567",
        "compras@ejemplo.co",
        "Calle 100 #15-20",
        Guid.CreateVersion7(),
        "Bogotá",
        Guid.CreateVersion7(),
        "Cundinamarca",
        null,
        false,
        false,
        true,
        DateTimeOffset.UtcNow,
        []);

    // Decisión del owner (2026-10-17): las observaciones se quedan en la cotización y en el Excel
    // de pedidos, pero el PDF que recibe el cliente ya no las imprime. Se comprueba sobre el JSON
    // que viaja a qcode-pdf, que es lo único que la plantilla puede dibujar.
    [Fact]
    public void ThePayloadSentToThePdfServiceCarriesNoNotes()
    {
        var document = Map(Response() with { Notes = "Los precios no incluyen transporte." });

        var json = System.Text.Json.JsonSerializer.Serialize(document, PayloadFormat);

        Assert.DoesNotContain("\"notes\"", json);
        Assert.DoesNotContain("transporte", json);
    }

    // La etiqueta del documento de la empresa emisora sigue su tipo, no un «NIT» fijo.
    [Theory]
    [InlineData("NIF", "NIF")]
    [InlineData(null, "NIT")]
    public void TheIssuerDocumentIsLabelledByItsType(string? documentType, string expectedLabel)
    {
        var billing = new QuotationBillingResponse(
            Guid.CreateVersion7(), "Empresa", "B12345678", documentType, null, null,
            "Bancolombia", "123", "COP");

        var document = Map(Response() with { BillingAccount = billing });

        Assert.Equal(expectedLabel, document.BillingAccount!.CompanyDocumentLabel);
    }

    // Spec 2026-11-17 §4.2: una empresa sin cuenta llega al PDF con su membrete y banco y número nulos.
    [Fact]
    public void AnAccountWithoutBankMapsNullBankFields()
    {
        var billing = new QuotationBillingResponse(
            Guid.CreateVersion7(), "Empresa Sin Cuenta S.A.S.", "900123456", "NIT", null, null, null, null, "COP");

        var document = Map(Response() with { BillingAccount = billing });

        Assert.NotNull(document.BillingAccount);
        Assert.Equal("Empresa Sin Cuenta S.A.S.", document.BillingAccount.CompanyName);
        Assert.Null(document.BillingAccount.BankName);
        Assert.Null(document.BillingAccount.AccountNumber);
    }

    [Fact]
    public void TheBillingResponseCarriesChargesVat()
    {
        var account = new QuotationBillingAccountDto(Guid.CreateVersion7(), null, null, "COP", ChargesVat: false);

        var response = QuotationResponseComposer.ToBillingResponse(account, null)!;

        Assert.False(response.ChargesVat);
        Assert.Null(response.BankName);
    }

    [Fact]
    public void TheBillingResponseCarriesTheCompanyDocumentType()
    {
        var account = new QuotationBillingAccountDto(Guid.CreateVersion7(), "Bancolombia", "123", "COP");
        var company = new QuotationCompanyRef(
            account.CompanyId, "Empresa", "B12345678", "NIF", "ES", true, null, null, []);

        Assert.Equal("NIF", QuotationResponseComposer.ToBillingResponse(account, company)!.CompanyDocumentType);
        Assert.Null(QuotationResponseComposer.ToBillingResponse(account, null)!.CompanyDocumentType);
    }

    // ---- Unidad de venta (spec 2026-11-18 §6) ----

    // Un tenant que no usa unidades imprime el PDF de hoy: con todas las líneas en Unit, ninguna lleva unidad.
    [Fact]
    public void AllUnitLinesOmitTheUnit()
    {
        var document = Map(Response());

        Assert.All(document.Items, line => Assert.Null(line.Unit));
    }

    // Con una sola línea que no es Unit, todas llevan la suya, incluida «unidad»: la columna se lee pareja.
    [Fact]
    public void AMixedDocumentLabelsEveryLine()
    {
        var response = Response();
        var items = response.Items.ToArray();
        var document = Map(response with
        {
            Items =
            [
                items[0] with { Quantity = 2m, Kind = "Service", SalesUnit = "Hour" },
                items[1] with { Quantity = 1m },
            ],
        });

        Assert.Equal(["horas", "unidad"], document.Items.Select(line => line.Unit));
    }

    // Plural y singular salen del backend con un diccionario cerrado; la plantilla sólo imprime el texto.
    [Theory]
    [InlineData(SalesUnit.Unit, 1, "unidad")]
    [InlineData(SalesUnit.Unit, 3, "unidades")]
    [InlineData(SalesUnit.Service, 1, "servicio")]
    [InlineData(SalesUnit.Service, 2, "servicios")]
    [InlineData(SalesUnit.Hour, 1, "hora")]
    [InlineData(SalesUnit.Hour, 2.5, "horas")]
    [InlineData(SalesUnit.Day, 1, "día")]
    [InlineData(SalesUnit.Day, 2, "días")]
    [InlineData(SalesUnit.Week, 2, "semanas")]
    [InlineData(SalesUnit.Month, 1, "mes")]
    [InlineData(SalesUnit.Month, 6, "meses")]
    [InlineData(SalesUnit.Year, 1, "año")]
    [InlineData(SalesUnit.Year, 2, "años")]
    [InlineData(SalesUnit.Kilogram, 3, "kg")]
    [InlineData(SalesUnit.Meter, 1, "m")]
    [InlineData(SalesUnit.SquareMeter, 12, "m²")]
    [InlineData(SalesUnit.Liter, 4, "l")]
    public void PluralFollowsQuantity(SalesUnit unit, double quantity, string expected) =>
        Assert.Equal(expected, SalesUnitLabels.Spanish(unit, (decimal)quantity));

    [Fact]
    public void EverySalesUnitHasASpanishLabel() =>
        Assert.All(Enum.GetValues<SalesUnit>(), unit => Assert.False(string.IsNullOrEmpty(SalesUnitLabels.Spanish(unit, 2m))));

    // Spec 2026-11-26 §6.5: el PDF de un proyecto lleva su alcance —fases, ítems y, por fase, su precio—, en el mismo orden
    // y sin los ids, que no se imprimen. Una cotización estándar no lleva nada.
    [Fact]
    public void AProjectQuotationCarriesItsScopeWithoutIds()
    {
        var scope = ProjectScope("PerPhase");

        var perPhase = Map(Response() with { Kind = "Project", Project = scope });
        var global = Map(Response() with { Kind = "Project", Project = ProjectScope("Global") });
        var standard = Map(Response());

        AssertCarries(scope, perPhase.Scope);
        Assert.True(perPhase.Scope!.ShowPhasePrices);
        Assert.False(global.Scope!.ShowPhasePrices);
        Assert.Null(standard.Scope);
        var payload = System.Text.Json.JsonSerializer.Serialize(perPhase.Scope, PayloadFormat);
        Assert.DoesNotContain("\"id\"", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(scope.Phases[0].Id.ToString(), payload, StringComparison.OrdinalIgnoreCase);
    }

    internal static ProjectScopeDto ProjectScope(string pricingMode) => new(
        Guid.CreateVersion7(),
        pricingMode,
        pricingMode == "Global" ? 1_000_000m : null,
        [
            new ProjectPhaseDto(
                Guid.CreateVersion7(), "Descubrimiento", pricingMode == "PerPhase" ? 600_000m : null,
                [
                    new ProjectItemDto(Guid.CreateVersion7(), "Talleres con el equipo de ventas"),
                    new ProjectItemDto(Guid.CreateVersion7(), "Mapa de procesos"),
                ]),
            new ProjectPhaseDto(Guid.CreateVersion7(), "Entrega", pricingMode == "PerPhase" ? 400_000m : null, []),
        ],
        pricingMode == "Global" ? [new ProjectItemDto(Guid.CreateVersion7(), "Soporte durante el lanzamiento")] : [],
        "COP",
        1_000_000m);

    internal static void AssertCarries(ProjectScopeDto expected, QuotationPdfScope? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(
            expected.Phases.Select(phase => (phase.Name, phase.Price)),
            actual.Phases.Select(phase => (phase.Name, phase.Price)));
        Assert.Equal(
            expected.Phases.SelectMany(phase => phase.Items).Select(item => item.Text),
            actual.Phases.SelectMany(phase => phase.Items).Select(item => item.Text));
        Assert.Equal(expected.Items.Select(item => item.Text), actual.Items.Select(item => item.Text));
    }

    // Spec 2026-12-15 de precio, CA-6: un plan se imprime desde la vista del cliente (no desde el detalle del líder), con el rótulo de
    // cada hito ya escrito en español. Sin plan, el documento es el de siempre.
    [Fact]
    public void APlanMapsPhasesMilestonesSupportAndNotes()
    {
        var prices = new ProjectPricingFixtures();
        var quotation = prices.PricedQuotation(
            new ProjectClientViewSettings(ShowPhasePrices: true, ShowHours: true),
            new ProjectSupport(30, 2_000_000m, prices.ImplantationType));
        var view = ProjectPricingFixtures.ClientViewOf(quotation);

        var document = QuotationPdfDocumentMapper.From(Response(), Calendar, logo: null, projectView: view);

        var plan = document.ProjectPlan!;
        Assert.Equal(
            ["Descubrimiento", "Construcción", "Pruebas", "Salida a producción", "App móvil"], plan.Phases.Select(phase => phase.Name));
        Assert.Equal([false, false, false, false, true], plan.Phases.Select(phase => phase.Optional));
        Assert.Equal([12_000_000m, 31_000_000m, 16_000_000m, 9_000_000m, 9_500_000m], plan.Phases.Select(phase => phase.Price));
        Assert.Equal([60m, 100m, 60m, 30m, 50m], plan.Phases.Select(phase => phase.Hours));
        Assert.True(plan.ShowHours);
        Assert.Equal(
            ["Al aprobar", "Al entregar Construcción", "Al cierre"], plan.Milestones.Select(milestone => milestone.When));
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre"], plan.Milestones.Select(milestone => milestone.Name));
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], plan.Milestones.Select(milestone => milestone.Base));
        Assert.Equal(
            [27_732_000m, 20_799_000m, 20_799_000m], plan.Milestones.Select(milestone => milestone.Total));
        Assert.Equal(new QuotationPdfPlanSupport(30, 2_000_000m, 380_000m), plan.Support);
        Assert.Equal(("Supuestos del cliente", "Fuera del alcance: hosting"), (plan.Assumptions, plan.Exclusions));
    }

    [Fact]
    public void ADateMilestoneIsLabelledWithItsDate()
    {
        var prices = new ProjectPricingFixtures();
        var quotation = prices.PricedQuotation();
        var view = ProjectPricingFixtures.ClientViewOf(quotation) with
        {
            Milestones =
            [
                new ProjectClientMilestoneDto(
                    Guid.CreateVersion7(), "Anticipo", "Date", null, new DateOnly(2027, 1, 15), 100m, 19m, 119m),
            ],
        };

        var plan = QuotationPdfDocumentMapper.From(Response(), Calendar, logo: null, projectView: view).ProjectPlan!;

        Assert.Equal("El 15 de enero de 2027", Assert.Single(plan.Milestones).When);
    }

    [Fact]
    public void WithoutAPlanThereIsNoProjectPlan()
    {
        var document = Map(Response());

        Assert.Null(document.ProjectPlan);
        Assert.Null(document.Scope);
    }

    // Tarjeta 554: con una variante por fase, la tabla de líneas deja deducir el precio de cada fase que la vista oculta; las líneas
    // no viajan a `qcode-pdf`. Los totales y la fase opcional (que conserva su precio) siguen.
    [Fact]
    public void APlanThatHidesPhasePricesCarriesNoLines()
    {
        var prices = new ProjectPricingFixtures();
        var quotation = prices.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false));
        var view = ProjectPricingFixtures.ClientViewOf(quotation);

        var document = QuotationPdfDocumentMapper.From(Response(), Calendar, logo: null, projectView: view, hideItems: true);

        Assert.Empty(document.Items);
        Assert.False(document.ShowItems);
        Assert.Equal([null, null, null, null, 9_500_000m], document.ProjectPlan!.Phases.Select(phase => phase.Price));
        Assert.Equal((1290857.15m, 245262.85m, 1536120m), (document.Subtotal, document.TaxAmount, document.Total));
    }

    [Fact]
    public void WithoutHidingTheDocumentKeepsItsLines()
    {
        var prices = new ProjectPricingFixtures();
        var view = ProjectPricingFixtures.ClientViewOf(prices.PricedQuotation());

        var withPlan = QuotationPdfDocumentMapper.From(Response(), Calendar, logo: null, projectView: view);
        var withoutPlan = Map(Response());

        foreach (var document in new[] { withPlan, withoutPlan })
        {
            Assert.True(document.ShowItems);
            Assert.Equal(["BRONCEADOR RITUAL DEL SOL", "COMBO JALEA REAL 3"], document.Items.Select(line => line.ProductName));
            Assert.Equal([366180m, 1169940m], document.Items.Select(line => line.LineTotal));
        }
    }

    private static QuotationResponse Response() => new(
        Guid.CreateVersion7(),
        "QUO-2026-0042",
        Client().Id,
        Client(),
        Guid.CreateVersion7(),
        "ana@qep.co",
        null,
        "Draft",
        new DateTimeOffset(2026, 9, 6, 10, 0, 0, TimeSpan.Zero),
        new DateOnly(2026, 9, 30),
        "Anticipado",
        "COP",
        1290857.15m,
        19m,
        245262.85m,
        227798.32m,
        1536120m,
        false,
        0m,
        1536120m,
        null,
        [],
        false,
        null,
        null,
        false,
        false,
        null,
        null,
        Guid.CreateVersion7(),
        null,
        DateTimeOffset.UtcNow,
        null,
        null,
        true,
        false,
        false,
        // El PDF no la imprime: viaja porque el contrato la exige. Coherente con las 24 unidades
        // de las dos lineas, que ya pasan el minimo -- una cotizacion con descuento del 15% no
        // podria decir que no lo alcanzo.
        new QuotationMinimumPurchaseResponse(true, 24m, 6m, "COP", 500_000m, 0m, 0m),
        [
            // 12 x 35.900 = 430.800; 15% = 64.620 con IVA = 54.302,52 sin IVA; linea = 366.180 con IVA adentro.
            // IVA contenido = 366.180 x 19 / 119 = 58.465,71; base = 307.714,29.
            new QuotationItemResponse(
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                "BRONCEADOR RITUAL DEL SOL",
                "BRO-01",
                null,
                [],
                12m,
                35900m,
                15m,
                54302.52m,
                30515m,
                307714.29m,
                19,
                58465.71m,
                1,
                nameof(QuotationDiscountOrigin.Own)),
            // 12 x 114.700 = 1.376.400; 15% = 206.460; linea = 1.169.940.
            // IVA contenido = 186.797,14; base = 983.142,86.
            new QuotationItemResponse(
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                "COMBO JALEA REAL 3",
                "JAL-03",
                null,
                [],
                12m,
                114700m,
                15m,
                173495.80m,
                97495m,
                983142.86m,
                19,
                186797.14m,
                2,
                nameof(QuotationDiscountOrigin.Own))
        ],
        // El PDF tampoco la imprime: viaja porque el contrato la exige, igual que la compra
        // minima de arriba.
        3,
        // Ni el piso global ni sus opciones ni la bandera de detal: son de la pantalla de
        // edicion, no del documento.
        null,
        false,
        [],
        // Sin envío registrado: el PDF del envío lo cubre su propia tarea.
        new ShippingResponse(false, null, null, 0m, 0, 0m, 0m),
        0m,
        0m,
        // Sin retenciones: la fila por retención del PDF es la Tarea 16.
        [],
        [],
        [],
        // El PDF no imprime los contactos: son del diálogo de envío.
        [],
        // Ni la explicación municipal ni el desglose de retenciones: son de la pantalla (spec retenciones por UVT §3).
        null,
        null,
        [],
        []);
}
