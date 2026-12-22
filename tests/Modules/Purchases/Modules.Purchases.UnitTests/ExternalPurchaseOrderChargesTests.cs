using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Spec 2026-12-18 (rama 2): la orden externa registra envío y retenciones escritos a mano. El sistema sólo suma (R2): dominio,
/// validador (R3), rechazo en la vinculada (R4), manejadores (R1, R7) y detalle/vista previa (R5, R6).
/// </summary>
public sealed class ExternalPurchaseOrderChargesTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid External = Guid.Parse("0196b8a0-0000-7000-8000-0000000000e1");
    private static readonly Guid Linked = PurchaseOrderTestData.SupplierId;
    private static readonly Guid Wholesaler = PurchaseOrderTestData.SupplierTenantId;

    private readonly FakeExecutionContext _context = new(TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakeMemberDirectory _members = new();

    public ExternalPurchaseOrderChargesTests()
    {
        _suppliers.Add(External, "Textiles del Valle");
        _suppliers.Add(Linked, "Mayorista Central", linkedTenantId: Wholesaler);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 7 × 10.000 al 19 %: subtotal 70.000, IVA 13.300. Envío 10.000 + IVA 1.900. Retefuente 2,5 % sobre 70.000 = 1.750.
    private static readonly PurchaseOrderFreightInput Freight = new(10_000m, 1_900m);

    private static readonly IReadOnlyList<PurchaseOrderWithholdingInput> Withholdings =
        [new("Retefuente", 2.5m, 70_000m, 1_750m)];

    // ───────────────────────── Dominio (R2) ─────────────────────────

    [Fact]
    public void AnExternalOrderSumsTheWrittenFreightAndWithholdings()
    {
        var order = PurchaseOrder.Create(
            TenantId, "OC-0001", External, null, "COP", null,
            [PurchaseOrderTestData.Line(quantity: 7m, unitCost: 10_000m)], PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now,
            charges: new ManualCharges(10_000m, 1_900m, [new WholesalerWithholding("Retefuente", 2.5m, 70_000m, 1_750m)]));

        var totals = order.Totals()!;

        Assert.Equal((70_000m, 13_300m, 95_200m), (totals.Subtotal, totals.Tax, totals.Total));
        Assert.Equal((10_000m, 1_900m, false), (totals.FreightSubtotal, totals.FreightTax, totals.VatSurplus));
        Assert.Equal((1_750m, 93_450m), (totals.RetentionAmount, totals.NetTotal));
        Assert.Equal(new WholesalerWithholding("Retefuente", 2.5m, 70_000m, 1_750m), Assert.Single(totals.Withholdings));
    }

    [Fact]
    public void TheRetentionIsTheSumOfTheWrittenAmountsNotAComputation()
    {
        // La base y la tasa no se multiplican: lo escrito es el monto (R2). 2,5 % de 70.000 serían 1.750 y acá se escribió 999.
        var order = PurchaseOrder.Create(
            TenantId, "OC-0001", External, null, "COP", null,
            [PurchaseOrderTestData.Line(quantity: 7m, unitCost: 10_000m)], PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now,
            charges: new ManualCharges(0m, 0m, [new("Retefuente", 2.5m, 70_000m, 999m), new("Rete ICA", 0.966m, 70_000m, 1m)]));

        var totals = order.Totals()!;

        Assert.Equal(1_000m, totals.RetentionAmount);
        Assert.Equal(83_300m - 1_000m, totals.NetTotal);
        Assert.Equal(2, order.Withholdings.Count);
        Assert.Equal([0, 1], order.Withholdings.Select(withholding => withholding.Sequence));
    }

    [Fact]
    public void ReplaceWithoutChargesClearsWhatWasThere()
    {
        var order = PurchaseOrder.Create(
            TenantId, "OC-0001", External, null, "COP", null, [PurchaseOrderTestData.Line()], PurchaseOrderTestData.MemberId,
            PurchaseOrderTestData.Now, charges: new ManualCharges(10m, 1.9m, [new("Retefuente", 2.5m, 20m, 0.5m)]));

        order.Replace(External, null, "COP", null, [PurchaseOrderTestData.Line()], PurchaseOrderTestData.Now);

        var totals = order.Totals()!;
        Assert.Equal((0m, 0m, 0m), (totals.FreightSubtotal, totals.FreightTax, totals.RetentionAmount));
        Assert.Empty(order.Withholdings);
    }

    [Fact]
    public void ReplaceWithChargesOverwritesThem()
    {
        var order = PurchaseOrder.Create(
            TenantId, "OC-0001", External, null, "COP", null, [PurchaseOrderTestData.Line()], PurchaseOrderTestData.MemberId,
            PurchaseOrderTestData.Now, charges: new ManualCharges(10m, 1.9m, [new("Retefuente", 2.5m, 20m, 0.5m)]));

        order.Replace(
            External, null, "COP", null, [PurchaseOrderTestData.Line()], PurchaseOrderTestData.Now,
            charges: new ManualCharges(5m, 0m, [new("Rete ICA", 1m, 20m, 0.2m)]));

        Assert.Equal((5m, 0m, 0.2m), (order.FreightSubtotal, order.FreightTaxAmount, order.RetentionAmount));
        Assert.Equal("Rete ICA", Assert.Single(order.Withholdings).Name);
    }

    [Fact]
    public void ALinkedOrderCannotCarryWrittenCharges()
    {
        Assert.Throws<ArgumentException>(() => PurchaseOrder.Create(
            TenantId, "OC-0007", Linked, Wholesaler, "COP", null, [PurchaseOrderTestData.LinkedLine()],
            PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now, charges: new ManualCharges(1m, 0m, [])));
    }

    [Fact]
    public void AnExternalOrderWithoutChargesTotalsAsBefore()
    {
        var totals = PurchaseOrderTestData.Order().Totals()!;

        Assert.Equal((20m, 3.8m, 23.8m, 0m, 0m, false, 0m), (
            totals.Subtotal, totals.Tax, totals.Total, totals.FreightSubtotal, totals.FreightTax, totals.VatSurplus, totals.RetentionAmount));
        Assert.Empty(totals.Withholdings);
    }

    // ───────────────────────── Validador (R3) ─────────────────────────

    public static TheoryData<string> Commands => new() { "create", "update", "preview" };

    [Theory]
    [MemberData(nameof(Commands))]
    public void AValidBodyWithFreightAndWithholdingsPasses(string command)
    {
        var result = Validate(command, new PurchaseOrderFreightInput(10_000m, 1_900m), [new("Retefuente", 2.5m, 70_000m, 1_750m)]);

        Assert.True(result.IsValid, string.Join(", ", result.Errors.Select(error => error.PropertyName)));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void AnEmptyWithholdingsListAndAbsentFreightPass(string command) =>
        Assert.True(Validate(command, null, []).IsValid);

    [Theory]
    [InlineData("create", -1, 0, "Freight.Subtotal")]
    [InlineData("update", 0, -0.01, "Freight.Tax")]
    [InlineData("preview", -5, -5, "Freight.Subtotal")]
    [InlineData("create", 10.005, 0, "Freight.Subtotal")]
    [InlineData("update", 0, 1.234, "Freight.Tax")]
    [InlineData("preview", 1_000_000_000_000, 0, "Freight.Subtotal")]
    public void FreightNeedsNonNegativeAmountsThatFitTheColumn(string command, double subtotal, double tax, string property)
    {
        var result = Validate(command, new PurchaseOrderFreightInput((decimal)subtotal, (decimal)tax), null);

        Assert.Contains(result.Errors, error => error.PropertyName == property);
    }

    [Fact]
    public void FreightAndWithholdingAmountsAcceptTwoDecimalsAndZero()
    {
        var result = Validate("create", new PurchaseOrderFreightInput(0m, 0.10m), [new("Retefuente", 0m, 0m, 0m), new("Rete ICA", 100m, 12.34m, 12.34m)]);

        Assert.True(result.IsValid, string.Join(", ", result.Errors.Select(error => error.PropertyName)));
    }

    // Un elemento nulo en la lista llegaba a ChargesOf y respondía 500 (NullReferenceException); debe ser un 422 con su ruta.
    [Theory]
    [MemberData(nameof(Commands))]
    public void ANullWithholdingIsAValidationErrorNotACrash(string command)
    {
        var result = Validate(command, null, [null!]);

        Assert.Contains(result.Errors, error => error.PropertyName == "Withholdings[0]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AWithholdingNeedsAName(string name)
    {
        var result = Validate("create", null, [new(name, 2.5m, 10m, 0.25m)]);

        Assert.Contains(result.Errors, error => error.PropertyName == "Withholdings[0].Name");
    }

    [Fact]
    public void AWithholdingNameOf120CharactersPassesAndOf121Fails()
    {
        Assert.True(Validate("create", null, [new(new string('a', 120), 1m, 1m, 1m)]).IsValid);

        var result = Validate("create", null, [new(new string('a', 121), 1m, 1m, 1m)]);

        Assert.Contains(result.Errors, error => error.PropertyName == "Withholdings[0].Name");
    }

    [Theory]
    [InlineData(-0.001, "Withholdings[1].RatePercent")]
    [InlineData(100.001, "Withholdings[1].RatePercent")]
    [InlineData(2.5555, "Withholdings[1].RatePercent")]
    public void TheRatePercentGoesFrom0To100WithThreeDecimals(double rate, string property)
    {
        var result = Validate("update", null, [new("Retefuente", 2.5m, 10m, 0.25m), new("Rete ICA", (decimal)rate, 10m, 0.25m)]);

        Assert.Contains(result.Errors, error => error.PropertyName == property);
        Assert.DoesNotContain(result.Errors, error => error.PropertyName.StartsWith("Withholdings[0]", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRatePercentBoundariesPass() =>
        Assert.True(Validate("create", null, [new("a", 0m, 1m, 0m), new("b", 100m, 1m, 1m), new("c", 0.966m, 1m, 0.01m)]).IsValid);

    [Theory]
    [InlineData(-1, 1, "Withholdings[0].Base")]
    [InlineData(1.005, 1, "Withholdings[0].Base")]
    [InlineData(1, -1, "Withholdings[0].Amount")]
    [InlineData(1, 0.001, "Withholdings[0].Amount")]
    [InlineData(1, 1_000_000_000_000, "Withholdings[0].Amount")]
    public void WithholdingAmountsAreNonNegativeWithTwoDecimals(double @base, double amount, string property)
    {
        var result = Validate("preview", null, [new("Retefuente", 2.5m, (decimal)@base, (decimal)amount)]);

        Assert.Contains(result.Errors, error => error.PropertyName == property);
    }

    // ───────────────────────── Manejadores (R1, R4, R7) ─────────────────────────

    [Fact]
    public async Task CreateStoresFreightAndWithholdingsAndTheDetailRepaintsThem()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var detail = await CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)], Freight, Withholdings),
            Ct);

        var order = Assert.Single(_orders.Orders);
        Assert.Equal((10_000m, 1_900m, 1_750m), (order.FreightSubtotal, order.FreightTaxAmount, order.RetentionAmount));
        AssertFullTotals(detail.Totals);
        Assert.Equal(new PurchaseOrderFreightDto(10_000m, 1_900m), detail.Freight);
        Assert.Equal([new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70_000m, 1_750m)], detail.Withholdings);
        Assert.Equal(95_200m, detail.RequestedTotal);
    }

    [Fact]
    public async Task CreateWithoutTheNewFieldsIsExactlyAsBefore()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var detail = await CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)]),
            Ct);

        Assert.Equal(new PurchaseOrderTotalsDto(70_000m, 13_300m, 83_300m), detail.Totals);
        Assert.Null(detail.Freight);
        Assert.Null(detail.Withholdings);
        Assert.Equal((0m, 0m, 0m), (Assert.Single(_orders.Orders).FreightSubtotal, _orders.Orders[0].FreightTaxAmount, _orders.Orders[0].RetentionAmount));
    }

    [Fact]
    public async Task CreateAuditsTheNewFieldsWithTheRestOfTheBody()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        await CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 1m, 10m)], Freight, Withholdings),
            Ct);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(["supplierId", "currency", "notes", "lines", "freight", "withholdings"], entry.ChangedFields);
    }

    [Fact]
    public async Task UpdateWithTheFieldsReplacesThemAndWithoutThemClearsThem()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);
        var created = await CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)], Freight, Withholdings),
            Ct);
        var order = Assert.Single(_orders.Orders);

        var replaced = await UpdateHandler().HandleAsync(
            new UpdatePurchaseOrderCommand(
                TenantId, order.Id.Value, created.Version, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)],
                new PurchaseOrderFreightInput(500m, 0m), [new("Rete ICA", 0.966m, 70_000m, 676.2m), new("Retefuente", 2.5m, 70_000m, 1_750m)]),
            Ct);

        Assert.Equal(new PurchaseOrderFreightDto(500m, 0m), replaced.Freight);
        Assert.Equal(2, replaced.Withholdings!.Count);
        Assert.Equal(("Rete ICA", "Retefuente"), (replaced.Withholdings[0].Name, replaced.Withholdings[1].Name));
        Assert.Equal(676.2m + 1_750m, replaced.Totals!.RetentionAmount);
        Assert.Equal(83_300m + 500m, replaced.Totals.Total);

        var cleared = await UpdateHandler().HandleAsync(
            new UpdatePurchaseOrderCommand(
                TenantId, order.Id.Value, replaced.Version, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)]),
            Ct);

        Assert.Null(cleared.Freight);
        Assert.Null(cleared.Withholdings);
        Assert.Equal(new PurchaseOrderTotalsDto(70_000m, 13_300m, 83_300m), cleared.Totals);
        Assert.Empty(order.Withholdings);
        Assert.Equal(["supplierId", "currency", "notes", "lines", "freight", "withholdings"], _audit.Entries[^1].ChangedFields);
    }

    [Fact]
    public async Task AValidationErrorOnTheNewFieldsWritesNothingAndSpendsNoNumber()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var error = await Assert.ThrowsAsync<ValidationException>(() => CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(
                TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 1m, 10m)],
                new PurchaseOrderFreightInput(-1m, 0m), [new("", 2.5m, 1m, 1m)]),
            Ct));

        Assert.Contains(error.Errors, failure => failure.PropertyName == "Freight.Subtotal");
        Assert.Contains(error.Errors, failure => failure.PropertyName == "Withholdings[0].Name");
        Assert.Empty(_orders.Orders);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    public const string LinkedFreightMessage =
        "Freight is only written on an order to an external supplier; a linked order receives it from the wholesaler's approval.";

    public const string LinkedWithholdingsMessage =
        "Withholdings are only written on an order to an external supplier; a linked order receives them from the wholesaler's approval.";

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task ALinkedOrderWithFreightOrWithholdingsIs422OnThoseFields(string command)
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        IReadOnlyList<PurchaseOrderLineInput> lines = [new PurchaseOrderLineInput(item.VariantId, 1m, null)];

        Func<Task<PurchaseOrderDetailDto>> action = command switch
        {
            "create" => () => CreateHandler().HandleAsync(new CreatePurchaseOrderCommand(TenantId, Linked, "COP", null, lines, Freight, Withholdings), Ct),
            "update" => async () =>
            {
                var created = await CreateHandler().HandleAsync(new CreatePurchaseOrderCommand(TenantId, Linked, "COP", null, lines), Ct);
                return await UpdateHandler().HandleAsync(
                    new UpdatePurchaseOrderCommand(TenantId, created.Id, created.Version, Linked, "COP", null, lines, Freight, Withholdings), Ct);
            },
            _ => async () =>
            {
                await PreviewHandler().HandleAsync(new PreviewPurchaseOrderCommand(TenantId, Linked, "COP", null, lines, Freight, Withholdings), Ct);
                return null!;
            },
        };

        var error = await Assert.ThrowsAsync<ValidationException>(action);

        Assert.Equal(
            [("Freight", LinkedFreightMessage), ("Withholdings", LinkedWithholdingsMessage)],
            error.Errors.Select(failure => (failure.PropertyName, failure.ErrorMessage)));
        // El borrador creado antes en "update" no cambió.
        Assert.All(_orders.Orders, order => Assert.Equal((0m, 0m, 0m), (order.FreightSubtotal, order.FreightTaxAmount, order.RetentionAmount)));
    }

    [Fact]
    public async Task ALinkedOrderWithOnlyWithholdingsOnlyFailsThatField()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);

        var error = await Assert.ThrowsAsync<ValidationException>(() => CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, Linked, "COP", null, [new PurchaseOrderLineInput(item.VariantId, 1m, null)], null, Withholdings),
            Ct));

        Assert.Equal("Withholdings", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(_orders.Orders);
    }

    [Fact]
    public async Task ALinkedOrderWithoutTheNewFieldsIsCreatedAsBefore()
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);

        var detail = await CreateHandler().HandleAsync(
            new CreatePurchaseOrderCommand(TenantId, Linked, "COP", null, [new PurchaseOrderLineInput(item.VariantId, 3m, null)], null, []),
            Ct);

        Assert.Equal(new PurchaseOrderTotalsDto(30_000m, 5_700m, 35_700m), detail.Totals);
        Assert.Null(detail.Freight);
        Assert.Null(detail.Withholdings);
    }

    // ───────────────────────── Vista previa (R5) ─────────────────────────

    [Fact]
    public async Task PreviewCarriesFreightWithholdingsAndTheNetTotal()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var preview = await PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)], Freight, Withholdings),
            Ct);

        AssertFullTotals(preview.Totals);
    }

    [Fact]
    public async Task PreviewWithoutTheNewFieldsIsExactlyAsBefore()
    {
        var variant = _catalog.Add("SKU-1", "Camiseta", 19m);

        var preview = await PreviewHandler().HandleAsync(
            new PreviewPurchaseOrderCommand(TenantId, External, "COP", null, [new PurchaseOrderLineInput(variant.VariantId, 7m, 10_000m)]),
            Ct);

        Assert.Equal(new PurchaseOrderTotalsDto(70_000m, 13_300m, 83_300m), preview.Totals);
    }

    // ───────────────────────── Detalle (R5, R6) ─────────────────────────

    [Fact]
    public async Task TheDetailOfALinkedOrderNeverCarriesTheWrittenFields()
    {
        _suppliers.Add(Linked, "Mayorista Central", linkedTenantId: Wholesaler);
        var order = PurchaseOrderTestData.SentLinkedOrder();

        var detail = await Composer().DetailAsync(order, Ct);

        Assert.Null(detail.Freight);
        Assert.Null(detail.Withholdings);
    }

    [Fact]
    public async Task ConfirmingAnExternalOrderKeepsFreightAndWithholdings()
    {
        var order = PurchaseOrder.Create(
            TenantId, "OC-0001", External, null, "COP", null, [PurchaseOrderTestData.Line(quantity: 7m, unitCost: 10_000m)],
            PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now,
            charges: new ManualCharges(10_000m, 1_900m, [new("Retefuente", 2.5m, 70_000m, 1_750m)]));
        order.Send(PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now);
        order.Confirm(PurchaseOrderTestData.AsRequested(order), PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now);

        var detail = await Composer().DetailAsync(order, Ct);

        Assert.Equal(95_200m, detail.Totals!.Total);
        Assert.Equal(93_450m, detail.Totals.NetTotal);
        Assert.Equal(new PurchaseOrderFreightDto(10_000m, 1_900m), detail.Freight);
        Assert.Equal(95_200m, detail.RequestedTotal);
    }

    // ───────────────────────── Helpers ─────────────────────────

    // Un record compara sus listas por referencia: se comparan las cifras y el desglose por separado.
    private static void AssertFullTotals(PurchaseOrderTotalsDto? totals)
    {
        Assert.NotNull(totals);
        Assert.Equal(
            new PurchaseOrderTotalsDto(70_000m, 13_300m, 95_200m, 10_000m, 1_900m, false, 1_750m, 93_450m),
            totals with { Withholdings = null });
        Assert.Equal([new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70_000m, 1_750m)], totals.Withholdings);
    }

    private PurchaseOrderLineBuilder Builder() => new(_suppliers, _catalog, _wholesale);

    private PurchaseOrderComposer Composer() => new(_context, _suppliers, _members, new FakeReceivingModeReader(), _catalog, _wholesale);

    private CreatePurchaseOrderHandler CreateHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), Builder(),
        new PurchaseOrderCreator(_context, new FakePurchaseOrderNumbers(), _orders, _audit), _unitOfWork, Composer(),
        new CreatePurchaseOrderValidator());

    private UpdatePurchaseOrderHandler UpdateHandler() => new(
        _context, new FakeMembership(), new FakePurchasesClock(PurchaseOrderTestData.Now), Builder(), _orders, _unitOfWork,
        _audit, Composer(), new UpdatePurchaseOrderValidator());

    private PreviewPurchaseOrderHandler PreviewHandler() => new(_context, Builder(), new PreviewPurchaseOrderValidator());

    private static ValidationResult Validate(
        string command, PurchaseOrderFreightInput? freight, IReadOnlyList<PurchaseOrderWithholdingInput>? withholdings)
    {
        IReadOnlyList<PurchaseOrderLineInput> lines = [new PurchaseOrderLineInput(Guid.CreateVersion7(), 2m, 10m)];
        return command switch
        {
            "create" => new CreatePurchaseOrderValidator().Validate(
                new CreatePurchaseOrderCommand(TenantId, External, "COP", null, lines, freight, withholdings)),
            "update" => new UpdatePurchaseOrderValidator().Validate(
                new UpdatePurchaseOrderCommand(TenantId, Guid.CreateVersion7(), 1, External, "COP", null, lines, freight, withholdings)),
            _ => new PreviewPurchaseOrderValidator().Validate(
                new PreviewPurchaseOrderCommand(TenantId, External, "COP", null, lines, freight, withholdings)),
        };
    }
}
