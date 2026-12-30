using System.Globalization;
using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using static Modules.Pos.UnitTests.PosFixtures;

namespace Modules.Pos.UnitTests;

public sealed class PosSaleTests
{
    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    // Spec 2026-11-10 §4.2: el costo se congela una vez, al crear; sin costo se congela como «sin costo».
    [Fact]
    public void CreateFreezesEachLineCostOnce()
    {
        var lines = new PosSaleLineInput[]
        {
            new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 11_900m, 0m, 19, 6_000m),
            new(Avena, Avena, "AV-01", "Avena granel (kg)", 1m, 5_000m, 0m, 0),
        };

        var sale = Sale(OpenSession(), lines, [Cash(20_000m)]);

        var costed = sale.Lines[0];
        Assert.Equal(6_000m, costed.UnitCost);
        Assert.Equal(LineCostSource.Manual, costed.CostSource);
        Assert.Equal(Now, costed.CostCapturedAt);
        var uncosted = sale.Lines[1];
        Assert.Null(uncosted.UnitCost);
        Assert.Equal(LineCostSource.Manual, uncosted.CostSource);
        Assert.Equal(Now, uncosted.CostCapturedAt);
    }

    // Spec 913: el importe de un plato partido lo fija la cuenta; cantidad y precio quedan los reales.
    [Fact]
    public void AFixedLineTotalKeepsQuantityAndPrice()
    {
        var item = Guid.CreateVersion7();
        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, OpenSession(),
            [new PosSaleLineInput(item, item, "PLT-1", "Plato", 0.5m, 33.33m, 0m, 19, FixedLineTotal: 16.66m)],
            [Cash(17m)], Now, rounding: Modules.Pos.Domain.Restaurant.TableCheck.FixedPrices);

        var line = Assert.Single(sale.Lines);
        Assert.Equal((16.66m, 2.66m, 14.00m), (line.LineTotal, line.TaxAmount, line.Subtotal));
        Assert.Equal((0.5m, 33.33m), (line.Quantity, line.UnitPrice));
        Assert.Equal(16.66m, sale.Total);
    }

    private static PosSale SaleWithoutCustomer(CashSession session, decimal unitPrice = 10_000m, decimal payment = 10_000m)
    {
        var item = Guid.CreateVersion7();
        return PosSale.Create(
            PosSaleId.New(), Fingerprint, session,
            [new PosSaleLineInput(item, item, "KIT-1", "Kit", 1m, unitPrice, 0m, 0)],
            [Cash(payment)], Now);
    }

    // Spec 2026-12-12 C1: Colombia no cambia.
    [Fact]
    public void ASaleWithoutCustomerInAColombianRegisterKeepsTheGenericNit()
    {
        var sale = SaleWithoutCustomer(OpenSession(country: "CO"));

        Assert.Equal("Consumidor final", sale.CustomerName);
        Assert.Equal("222222222222", sale.CustomerIdentificationNumber);
    }

    // Spec 2026-12-12 C2: una caja abierta antes de la columna no tiene país y vende como siempre.
    [Fact]
    public void ASaleWithoutCustomerInARegisterWithoutCountryUsesTheColombianRule()
    {
        var sale = SaleWithoutCustomer(OpenSession(country: null));

        Assert.Equal("222222222222", sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void ASaleWithoutCustomerInASpanishRegisterHasNoDocument()
    {
        var sale = SaleWithoutCustomer(OpenSession(currency: "EUR", country: "ES"), 100m, 100m);

        Assert.Equal("Consumidor final", sale.CustomerName);
        Assert.Null(sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void ASaleWithoutCustomerInAnotherCountryRegisterHasNoDocument()
    {
        var sale = SaleWithoutCustomer(OpenSession(currency: "USD", country: "US"), 5_000m, 5_000m);

        Assert.Equal("Consumidor final", sale.CustomerName);
        Assert.Null(sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void ASaleWithoutCustomerInASpanishEuroRegisterOverTheLimitIs422()
    {
        var session = OpenSession(currency: "EUR", country: "ES");

        var error = Assert.Throws<FinalConsumerOverLimitException>(() => SaleWithoutCustomer(session, 400.01m, 401m));

        Assert.Equal("pos.sale.final_consumer_over_limit", error.Code);
        Assert.Equal(400m, error.ProblemExtensions["limit"]);
        Assert.Equal("EUR", error.ProblemExtensions["currency"]);
    }

    [Fact]
    public void ASaleWithoutCustomerInASpanishEuroRegisterAtTheLimitPasses()
    {
        var sale = SaleWithoutCustomer(OpenSession(currency: "EUR", country: "ES"), 400m, 400m);

        Assert.Equal(400m, sale.Total);
    }

    [Fact]
    public void ASaleWithACustomerInASpanishRegisterHasNoLimit()
    {
        var item = Guid.CreateVersion7();
        var customer = new PosSaleCustomer(Guid.CreateVersion7(), "Ana Pérez", "NIF", "12345678Z");

        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, OpenSession(currency: "EUR", country: "ES"),
            [new PosSaleLineInput(item, item, "KIT-1", "Kit", 1m, 5_000m, 0m, 0)],
            [Cash(5_000m)], Now, customer);

        Assert.Equal("12345678Z", sale.CustomerIdentificationNumber);
        Assert.Equal(5_000m, sale.Total);
    }

    // La moneda es la de la caja, congelada al abrir: cambiar la del tenant con la caja abierta no
    // mezcla monedas dentro de un mismo arqueo.
    [Fact]
    public void ASaleInheritsTheSessionCurrencyNotALiveValue()
    {
        var session = OpenSession(currency: "USD");

        var sale = Sale(session);

        Assert.Equal("USD", sale.Currency);
    }

    // Spec 2026-10-27: en dólares, con la regla (2, Up), el unitario descontado sube al centavo y la línea sale de ahí.
    [Fact]
    public void ASaleInDollarsRoundsTheUnitUp()
    {
        var rule = new PriceRounding(2, PriceRoundingMode.Up);
        var item = Guid.CreateVersion7();

        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, OpenSession(currency: "USD"),
            [new PosSaleLineInput(item, item, "KIT-1", "Kit", 10m, 13.19m, 15m, 0)],
            [Card(112.20m)], Now, rounding: rule);

        Assert.Equal(112.20m, sale.Total);
        Assert.Equal(19.70m, sale.DiscountAmount);
        Assert.Equal(rule, sale.PriceRounding);
    }

    // Fix 2026-10-14: POS cobra igual que la cotización en COP — el unitario descontado en pesos
    // enteros. 100 kits 7703 a 35.000 con 33,33% son 2.333.500, no 2.333.450.
    [Fact]
    public void InPesosASaleChargesTheDiscountedUnitPriceInWholePesos()
    {
        var session = OpenSession();
        var keratina = Guid.CreateVersion7();

        var sale = Sale(
            session,
            [new(keratina, keratina, "7703", "Kit keratina 120 ml", 100m, 35_000m, 33.33m, 19)],
            [Cash(2_333_500m)]);

        Assert.Equal(2_333_500m, sale.Total);
        Assert.Equal(1_166_500m, sale.DiscountAmount);
        Assert.Equal(0m, sale.ChangeAmount);
    }

    [Fact]
    public void CreateComputesTheWorkedExampleToTheCent()
    {
        var session = OpenSession();

        var sale = Sale(session);

        Assert.Equal(34_042.86m, sale.Subtotal);
        Assert.Equal(3_847.14m, sale.TaxAmount);
        Assert.Equal(2_380m, sale.DiscountAmount);
        Assert.Equal(37_890m, sale.Total);
        Assert.Equal(2_110m, sale.ChangeAmount);
        Assert.Equal(PosSaleStatus.Completed, sale.Status);
        Assert.Equal(session.Id, sale.CashSessionId);
        Assert.Equal(session.CashierId, sale.CashierId);
        Assert.Equal(TenantId, sale.TenantId);
        Assert.Equal(Fingerprint, sale.RequestFingerprint);
        Assert.Equal(string.Empty, sale.SaleNumber);
        Assert.Equal<int>([1, 2, 3], sale.Lines.Select(line => line.Position));
        Assert.Equal(21_420m, sale.Lines[0].LineTotal);
        Assert.Collection(
            sale.Payments,
            card =>
            {
                Assert.Equal(PosPaymentMethod.Card, card.Method);
                Assert.Equal(20_000m, card.Amount);
                Assert.Null(card.Tendered);
                Assert.Equal("1234", card.Reference);
                Assert.Equal(1, card.Position);
            },
            cash =>
            {
                Assert.Equal(PosPaymentMethod.Cash, cash.Method);
                Assert.Equal(17_890m, cash.Amount);
                Assert.Equal(20_000m, cash.Tendered);
                Assert.Null(cash.Reference);
                Assert.Equal(2, cash.Position);
            });
        Assert.Equal(sale.Total, sale.Payments.Sum(payment => payment.Amount));
    }

    [Fact]
    public void ASaleWithACustomerKeepsItsSnapshot()
    {
        var id = Guid.CreateVersion7();
        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, OpenSession(), WorkedExampleLines(), [Card(20_000m, "1234"), Cash(20_000m)], Now,
            new PosSaleCustomer(id, "Laura Gómez", "CC", "1020304050"));

        Assert.Equal(id, sale.CustomerId);
        Assert.Equal("Laura Gómez", sale.CustomerName);
        Assert.Equal("CC", sale.CustomerIdentificationType);
        Assert.Equal("1020304050", sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void ACustomerWithoutDocumentNeverTakesTheFinalConsumerNumber()
    {
        var id = Guid.CreateVersion7();
        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, OpenSession(), WorkedExampleLines(), [Card(20_000m, "1234"), Cash(20_000m)], Now,
            new PosSaleCustomer(id, "Laura de WhatsApp", null, null));

        Assert.Equal(id, sale.CustomerId);
        Assert.Null(sale.CustomerIdentificationType);
        Assert.Null(sale.CustomerIdentificationNumber);
        Assert.NotEqual("222222222222", sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void WithoutCustomerTheSaleKeepsTheFinalConsumerNumber()
    {
        var sale = Sale(OpenSession());

        Assert.Null(sale.CustomerId);
        Assert.Equal("222222222222", sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void ASaleWithoutACustomerIsTheFinalConsumer()
    {
        var sale = Sale(OpenSession());

        Assert.Null(sale.CustomerId);
        Assert.Equal("Consumidor final", sale.CustomerName);
        Assert.Null(sale.CustomerIdentificationType);
        Assert.Equal("222222222222", sale.CustomerIdentificationNumber);
    }

    [Fact]
    public void TaxBreakdownGroupsByRateInOrder()
    {
        var sale = Sale(OpenSession());

        Assert.Equal<PosTaxBreakdownEntry>(
            [
                new PosTaxBreakdownEntry(0, 7_500m, 0m),
                new PosTaxBreakdownEntry(5, 8_542.86m, 427.14m),
                new PosTaxBreakdownEntry(19, 18_000m, 3_420m),
            ],
            sale.TaxBreakdown());
    }

    // El carrito sólo acumula cantidad sobre la línea sin descuento, así que el mismo producto
    // puede llegar en dos líneas.
    [Fact]
    public void TheSameProductOnTwoLinesKeepsBothLines()
    {
        var sale = Sale(
            OpenSession(),
            [
                new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 11_900m, 10m, 19),
                new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 11_900m, 0m, 19),
            ],
            [Cash(30_000m)]);

        Assert.Equal(2, sale.Lines.Count);
        Assert.Equal(10_710m + 11_900m, sale.Total);
    }

    [Fact]
    public void CardOnlyAndTransferOnlyNeedNoCashLine()
    {
        Assert.Equal(37_890m, Sale(OpenSession(), payments: [Card(37_890m)]).Total);
        Assert.Equal(0m, Sale(OpenSession(), payments: [Transfer(37_890m)]).ChangeAmount);
    }

    [Fact]
    public void ExactCashLeavesNoChange()
    {
        var sale = Sale(OpenSession(), payments: [Cash(37_890m)]);

        Assert.Equal(0m, sale.ChangeAmount);
        Assert.Equal(37_890m, sale.Payments.Single().Amount);
    }

    // Regla 8: con total 0, un único Cash con recibido 0, y es la única venta cuyo Cash guarda 0.
    [Fact]
    public void AZeroTotalTakesASingleCashWithZeroTendered()
    {
        var sale = Sale(
            OpenSession(),
            [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 11_900m, 100m, 19)],
            [Cash(0m)]);

        Assert.Equal(0m, sale.Total);
        var cash = Assert.Single(sale.Payments);
        Assert.Equal(0m, cash.Amount);
        Assert.Equal(0m, cash.Tendered);
        Assert.Equal(0m, sale.ChangeAmount);
    }

    public static TheoryData<string, PosPaymentInput[]> RejectedPayments => new()
    {
        { "pos.sale.payment_required", [] },
        { "pos.sale.too_many_payments", [Card(1m), Card(1m), Card(1m), Card(1m), Card(1m), Cash(40_000m)] },
        { "pos.sale.duplicate_cash_payment", [Cash(20_000m), Cash(20_000m)] },
        { "pos.sale.payment_amount_invalid", [Card(0m), Cash(40_000m)] },
        { "pos.sale.payment_amount_invalid", [Card(1.005m), Cash(40_000m)] },
        { "pos.sale.payment_amount_invalid", [new PosPaymentInput(PosPaymentMethod.Card, null, null, null), Cash(40_000m)] },
        { "pos.sale.tendered_only_for_cash", [new PosPaymentInput(PosPaymentMethod.Card, 37_890m, 37_890m, null)] },
        { "pos.sale.tendered_invalid", [new PosPaymentInput(PosPaymentMethod.Cash, null, null, null)] },
        { "pos.sale.tendered_invalid", [Cash(-1m)] },
        { "pos.sale.tendered_invalid", [Cash(100_000_000.01m)] },
        { "pos.sale.tendered_invalid", [Cash(40_000.005m)] },
        { "pos.sale.cash_amount_not_allowed", [new PosPaymentInput(PosPaymentMethod.Cash, 37_890m, 40_000m, null)] },
        { "pos.sale.payment_exceeds_total", [Card(40_000m)] },
        { "pos.sale.payment_insufficient", [Cash(37_889.99m)] },
        { "pos.sale.payment_insufficient", [Card(20_000m)] },
        { "pos.sale.cash_payment_unneeded", [Card(37_890m), Cash(0m)] },
    };

    [Theory]
    [MemberData(nameof(RejectedPayments))]
    public void EachPaymentRuleRejectsWithItsCode(string code, PosPaymentInput[] payments)
    {
        var session = OpenSession();

        var error = Assert.Throws<PosDomainException>(() => Sale(session, payments: payments));

        Assert.Equal(code, error.Code);
    }

    // Regla 8 y decisión 46: una venta en cero no recibe billete ni da cambio. Create no toca la
    // caja, así que no hay nada más que comprobar que el código.
    [Fact]
    public void AZeroTotalWithTenderedIsRejected()
    {
        var error = Assert.Throws<PosDomainException>(() => Sale(
            OpenSession(),
            [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 11_900m, 100m, 19)],
            [Cash(5_000m)]));

        Assert.Equal("pos.sale.tendered_invalid", error.Code);
    }

    // Dos importes enormes sumados desbordarían decimal (500); cada uno se compara con el total antes.
    [Fact]
    public void HugeCardAmountsAreRejectedByTheDomainNotByAnOverflow()
    {
        var huge = 50_000_000_000_000_000_000_000_000_000m;

        var error = Assert.Throws<PosDomainException>(() =>
            Sale(OpenSession(), payments: [Card(huge), Card(huge)]));

        Assert.Equal("pos.sale.payment_exceeds_total", error.Code);
    }

    [Fact]
    public void AZeroTotalPaidByCardExceedsTheTotal()
    {
        var error = Assert.Throws<PosDomainException>(() => Sale(
            OpenSession(),
            [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 0m, 0m, 19)],
            [Card(1m)]));

        Assert.Equal("pos.sale.payment_exceeds_total", error.Code);
    }

    [Theory]
    [InlineData("0", "0", "pos.sale.quantity_invalid")]
    [InlineData("100000", "0", "pos.sale.quantity_invalid")]
    [InlineData("1.005", "0", "pos.sale.quantity_invalid")]
    [InlineData("1", "100.01", "pos.sale.discount_out_of_range")]
    [InlineData("1", "-1", "pos.sale.discount_out_of_range")]
    [InlineData("1", "7.005", "pos.sale.discount_out_of_range")]
    public void LinesRejectQuantityAndDiscountOutOfRangeOrScale(string quantity, string discount, string code)
    {
        var error = Assert.Throws<PosDomainException>(() => Sale(
            OpenSession(),
            [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", D(quantity), 11_900m, D(discount), 19)],
            [Cash(100_000_000m)]));

        Assert.Equal(code, error.Code);
    }

    // Decisión A (2026-10-08): lo que no cabe en numeric(14,2) es un 422 del dominio, no el 22003
    // de Npgsql (500). Se paga con Cash(0) a propósito: el tope va antes que las reglas de pago.
    public static TheoryData<PosSaleLineInput[]> AmountsThatDoNotFit => new()
    {
        // 99 999 × 20 000 000 = 1,99998e12: la cantidad cabe, el total no.
        { [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 99_999m, 20_000_000m, 0m, 19)] },
        // Cada línea cabe; la suma de las dos no.
        {
            [
                new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 600_000_000_000m, 0m, 19),
                new(Avena, Avena, "AV-01", "Avena granel (kg)", 1m, 600_000_000_000m, 0m, 0),
            ]
        },
        // Con 100 % de descuento el total es 0, pero el descuento también se guarda en (14,2).
        { [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 99_999m, 20_000_000m, 100m, 19)] },
        // El total cabe (1e10), pero el precio unitario se guarda tal cual en sale_lines.unit_price.
        { [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 0.01m, 1_000_000_000_000m, 0m, 0)] },
    };

    [Theory]
    [MemberData(nameof(AmountsThatDoNotFit))]
    public void AnAmountThatDoesNotFitTheColumnIsRejectedBeforeThePayments(PosSaleLineInput[] lines)
    {
        var error = Assert.Throws<PosDomainException>(() => Sale(OpenSession(), lines, [Cash(0m)]));

        Assert.Equal("pos.sale.total_too_large", error.Code);
    }

    // En USD: el tope lleva centavos, y en COP el precio se cobra en pesos enteros (fix
    // 2026-10-14), así que 999.999.999.999,99 se cobraría 1.000.000.000.000 y lo pasaría.
    [Fact]
    public void ATotalExactlyAtTheMaximumIsAccepted()
    {
        var sale = Sale(
            OpenSession(currency: "USD"),
            [new(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, PosLimits.MaxAmount, 0m, 0)],
            [Card(PosLimits.MaxAmount)]);

        Assert.Equal(999_999_999_999.99m, sale.Total);
    }

    [Fact]
    public void ASaleNeedsBetweenOneAndTwoHundredLines()
    {
        var none = Assert.Throws<PosDomainException>(() => Sale(OpenSession(), [], [Cash(0m)]));
        var line = new PosSaleLineInput(Shampoo, Shampoo, "SH-400", "Shampoo 400 ml", 1m, 1m, 0m, 0);
        var tooMany = Assert.Throws<PosDomainException>(() =>
            Sale(OpenSession(), Enumerable.Repeat(line, 201).ToArray(), [Cash(1_000m)]));

        Assert.Equal("pos.sale.lines_required", none.Code);
        Assert.Equal("pos.sale.too_many_lines", tooMany.Code);
    }

    [Fact]
    public void ACashLineIgnoresAReferenceAndTrimsCardReferences()
    {
        var sale = Sale(
            OpenSession(),
            payments: [Card(20_000m, "  1234  "), new PosPaymentInput(PosPaymentMethod.Cash, null, 20_000m, "x")]);

        Assert.Equal("1234", sale.Payments[0].Reference);
        Assert.Null(sale.Payments[1].Reference);
    }

    [Fact]
    public void AssignNumberFormatsAndCanOnlyHappenOnce()
    {
        var sale = Sale(OpenSession());

        sale.AssignNumber(42);

        Assert.Equal("POS-000042", sale.SaleNumber);
        Assert.Throws<InvalidOperationException>(() => sale.AssignNumber(43));
        Assert.Equal("POS-1000000", PosSaleNumber.Format(1_000_000));
    }

    [Fact]
    public void VoidRecordsWhoWhenAndWhyAndOnlyOnce()
    {
        var sale = Sale(OpenSession());
        var admin = new MemberId(Guid.CreateVersion7());

        sale.Void("  Cliente se arrepintió  ", admin, Now.AddMinutes(5));

        Assert.Equal(PosSaleStatus.Voided, sale.Status);
        Assert.Equal("Cliente se arrepintió", sale.VoidReason);
        Assert.Equal(admin, sale.VoidedBy);
        Assert.Equal(Now.AddMinutes(5), sale.VoidedAt);
        var again = Assert.Throws<PosDomainException>(() => sale.Void("Otra vez", admin, Now));
        Assert.Equal("pos.sale.already_voided", again.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void VoidNeedsAReason(string reason)
    {
        var sale = Sale(OpenSession());

        var error = Assert.Throws<PosDomainException>(() =>
            sale.Void(reason, new MemberId(Guid.CreateVersion7()), Now));

        Assert.Equal("pos.sale.void_reason_required", error.Code);
        Assert.Equal(PosSaleStatus.Completed, sale.Status);
    }

    [Theory]
    [InlineData(PosSaleStatus.Completed, true, null)]
    [InlineData(PosSaleStatus.Voided, false, "AlreadyVoided")]
    public void VoidabilityDescribesTheSaleNotTheCaller(PosSaleStatus status, bool voidable, string? reason)
    {
        Assert.Equal((voidable, reason), PosVoidability.For(status));
    }

    // Spec 2026-10-20 §3.4: el nombre visible de una variante puede pasar de los 200 de
    // pos.sale_lines.product_name. La línea guarda el nombre ya recortado (SnapshotText.Fit), con el
    // resto de la foto intacta, en vez de dejar que Postgres responda un 500.
    [Fact]
    public void ASaleLineStoresTheCutName()
    {
        var variant = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var longName = new string('c', 195) + " – XL / Azul";

        var sale = Sale(
            OpenSession(),
            [new(variant, product, "CAM-XL", longName, 1m, 30_000m, 0m, 19)],
            [Cash(30_000m)]);

        var line = Assert.Single(sale.Lines);
        Assert.Equal((variant, product, "CAM-XL"), (line.VariantId, line.ProductId, line.ProductCode));
        Assert.Equal(PosSaleLine.ProductNameMaxLength, line.ProductName.Length);
        Assert.Equal(new string('c', 195) + " – X…", line.ProductName);
    }
}
