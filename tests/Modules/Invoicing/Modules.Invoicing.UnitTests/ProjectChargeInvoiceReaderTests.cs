using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>La disponibilidad y la vista previa de la factura de un cobro (spec 2026-12-23, tarjeta 676): una sola lista de todo lo que
/// falta y la factura que el proveedor armó. El cobro y el proveedor son los bordes.</summary>
public sealed class ProjectChargeInvoiceReaderTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid ChargeId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly InvoiceMissing PreInvoice = new("projects.charge.pre_invoice_not_accepted", null, null);
    private static readonly InvoiceMissing PurchaseOrder = new("projects.charge.purchase_order_required", null, null);
    private static readonly InvoiceMissing Identification = new("customer_identification_missing", null, null);
    private static readonly InvoiceMissing Variant = new("variant_unlinked", "v1", "Horas (Desarrollo)");

    private readonly ChargeSource _charges = new();
    private ScriptedProvider _provider = new("scripted")
    {
        Refusal = _ => null,
        Usable = () => { },
        ProjectPreparation = _ => Ready(),
    };

    private bool _assigned = true;
    private bool _registered = true;

    // La mesa 16: base 1.760.000, IVA 27.866,67 y total 1.787.866,67; se le paga 1.594.266,67 porque retiene 193.600.
    private static InvoicingProjectCharge Charge(
        IReadOnlyList<InvoiceMissing>? missing = null, bool canBePrepared = true, Guid? companyId = null, bool withCompany = true,
        bool? isConfirmed = null) =>
        new(
            ProjectId, ChargeId, 3, "COP", new DateOnly(2026, 12, 23), withCompany ? companyId ?? CompanyId : null, 1_760_000m,
            27_866.67m, 1_787_866.67m, canBePrepared, isConfirmed ?? canBePrepared, [], missing ?? [],
            [
                new InvoicingChargeLine(Guid.CreateVersion7(), "Horas (Desarrollo)", 146_666.67m, 19, 27_866.67m),
                new InvoicingChargeLine(Guid.CreateVersion7(), "Horas (Capacitación)", 1_613_333.33m, 0, 0m),
            ],
            [],
            "Bancolombia", "000-123456",
            new InvoicingBilledParty(
                false, InvoicingPersonType.Juridica, InvoicingIdentificationType.Nit, "900.123.456-7", "Verde Esencial S.A.S.",
                "Calle 10", null, null, "CO", "compras@verde.co", "3109352187", null, false),
            Guid.CreateVersion7(), "Walter Trabajador", "Cobro 12. Horas. Proyecto Portal.");

    private static InvoicePreparation.Ready Ready(decimal exemptBase = 1_613_333.33m) =>
        new InvoicePreparation.Ready(
            [
                new PreparedInvoice(
                    InvoiceKind.ProjectCharge, """{"a":1}""", 1_594_266.67m,
                    [new PreparedPayment(null, "5101", 1_594_266.67m, new DateOnly(2026, 12, 23))],
                    new PreparedInvoiceDetail(
                        [
                            new PreparedInvoiceLine("Horas (Desarrollo)", 1m, 146_666.67m, 19, 27_866.67m),
                            new PreparedInvoiceLine("Horas (Capacitación)", 1m, exemptBase, 0, 0m),
                        ],
                        [new PreparedWithholding("ReteFuente", "Retefuente", 11m, 193_600m)],
                        "Cobro 12. Horas. Proyecto Portal.")),
            ],
            OrderVersion: 2);

    private (GetProjectChargeInvoiceAvailabilityHandler Availability, PreviewProjectChargeInvoiceHandler Preview) Handlers()
    {
        var assignments = new FakeAssignmentRepository();
        if (_assigned)
        {
            var row = CompanyInvoicingProvider.Create(TenantId, CompanyId, Now);
            row.Assign("scripted", ConnectionId, Now);
            assignments.Rows.Add(row);
        }

        var reader = new ProjectChargeInvoiceReader(
            _charges, new FakeCompanyDirectory().With(CompanyId, "QCode S.A.S.", "900"), assignments,
            _registered ? [_provider] : []);
        var context = new IssuerContext(TenantId);
        return (
            new GetProjectChargeInvoiceAvailabilityHandler(context, new NoModuleRegistry(), InvoicingDoubles.Access(), reader),
            new PreviewProjectChargeInvoiceHandler(context, new NoModuleRegistry(), InvoicingDoubles.Access(), reader));
    }

    private Task<ProjectChargeInvoiceAvailabilityDto> AvailabilityAsync() =>
        Handlers().Availability.HandleAsync(
            new GetProjectChargeInvoiceAvailabilityQuery(TenantId, ProjectId, ChargeId), TestContext.Current.CancellationToken);

    private Task<ProjectChargeInvoicePreviewDto> PreviewAsync() =>
        Handlers().Preview.HandleAsync(
            new PreviewProjectChargeInvoiceQuery(TenantId, ProjectId, ChargeId), TestContext.Current.CancellationToken);

    private static InvoiceMissingDto Dto(InvoiceMissing missing) => new(missing.Code, missing.Reference, missing.Label);

    private static InvoiceMissingDto Dto(string code) => new(code, null, null);

    [Fact]
    public async Task EverythingMissingComesTogether()
    {
        _charges.Charge = Charge([PreInvoice, PurchaseOrder, Identification]);
        _provider.ProjectPreparation = _ => new InvoicePreparation.NotReady([Identification, Variant]);
        _provider.Usable = () => throw new InvoicingConnectionUnavailableException("paused");

        var availability = await AvailabilityAsync();

        Assert.False(availability.Available);
        Assert.Equal(
            [Dto(PreInvoice), Dto(PurchaseOrder), Dto(Identification), Dto(Variant), Dto("invoicing.connection_unavailable")],
            availability.Missing);
        Assert.Equal(("QCode S.A.S.", "scripted"), (availability.CompanyName, availability.Provider!.Key));
    }

    [Fact]
    public async Task AReadyChargeIsShownWithTheFiguresOfTheCharge()
    {
        _charges.Charge = Charge();

        var availability = await AvailabilityAsync();
        var preview = await PreviewAsync();

        Assert.True(availability.Available);
        Assert.Empty(availability.Missing);
        Assert.Null(preview.TotalsMismatch);
        var draft = preview.Draft!;
        Assert.Equal(("ProjectCharge", "COP", "Cobro 12. Horas. Proyecto Portal."), (draft.Kind, draft.Currency, draft.Observations));
        Assert.Equal(
            (1_760_000m, 27_866.67m, 1_787_866.67m, 193_600m, 1_594_266.67m),
            (draft.Subtotal, draft.TaxAmount, draft.Total, draft.WithholdingAmount, draft.NetTotal));
        Assert.Equal(
            [
                new ProjectChargeInvoiceLineDto("Horas (Desarrollo)", 1m, 146_666.67m, 19, 27_866.67m),
                new ProjectChargeInvoiceLineDto("Horas (Capacitación)", 1m, 1_613_333.33m, 0, 0m),
            ],
            draft.Lines);
        Assert.Equal([new ProjectChargeInvoiceWithholdingDto("ReteFuente", "Retefuente", 11m, 193_600m)], draft.Withholdings);
        Assert.Equal(
            new InvoiceDraftPaymentDto(null, "5101", 1_594_266.67m, new DateOnly(2026, 12, 23)), Assert.Single(draft.Payments));
    }

    // El anticipo lo cubrió todo: no se arma ni se llama al proveedor, pero la empresa y su conexión faltan igual.
    [Fact]
    public async Task AChargeWithNothingToBillStillTellsWhatItsCompanyLacks()
    {
        var nothing = new InvoiceMissing("projects.charge.nothing_to_bill", null, null);
        _provider.ProjectPreparation = _ => throw new InvalidOperationException("The provider must not be asked.");

        _charges.Charge = Charge([nothing], canBePrepared: false, isConfirmed: true);
        _assigned = false;
        var withoutConnection = await AvailabilityAsync();
        _charges.Charge = Charge([nothing], canBePrepared: false, isConfirmed: true, withCompany: false);
        var withoutCompany = await AvailabilityAsync();

        Assert.Equal([Dto(nothing), Dto("invoicing.invoice.no_connection")], withoutConnection.Missing);
        Assert.Equal([Dto(nothing), Dto("invoicing.invoice.no_company")], withoutCompany.Missing);
    }

    [Fact]
    public async Task WithoutAConnectionTheRestIsStillTold()
    {
        _charges.Charge = Charge([PreInvoice, Identification]);
        _assigned = false;
        _provider.ProjectPreparation = _ => throw new InvalidOperationException("The provider must not be asked.");

        var availability = await AvailabilityAsync();

        Assert.Equal([Dto(PreInvoice), Dto(Identification), Dto("invoicing.invoice.no_connection")], availability.Missing);
        Assert.Null(availability.Provider);
    }

    [Fact]
    public async Task WithoutACompanyThatIsOneMoreItem()
    {
        _charges.Charge = Charge([PreInvoice], withCompany: false);

        var availability = await AvailabilityAsync();

        Assert.Equal([Dto(PreInvoice), Dto("invoicing.invoice.no_company")], availability.Missing);
        Assert.Null(availability.CompanyName);
    }

    [Theory]
    [InlineData(InvoicePreparationRefusal.CurrencyUnsupported, "invoicing.invoice.currency_unsupported")]
    [InlineData(InvoicePreparationRefusal.NotConfigured, "invoicing.invoice.no_connection")]
    public async Task ARefusalOfTheProviderIsOneMoreItem(InvoicePreparationRefusal refusal, string code)
    {
        _charges.Charge = Charge([PreInvoice]);
        _provider.Refusal = _ => refusal;
        _provider.ProjectPreparation = _ => throw new InvalidOperationException("A refused provider is not asked to prepare.");

        var preview = await PreviewAsync();

        Assert.Equal([Dto(PreInvoice), Dto(code)], preview.Missing);
        Assert.Null(preview.Draft);
    }

    [Fact]
    public async Task AProviderThatIsNoLongerRegisteredIsAnUnavailableConnection()
    {
        _charges.Charge = Charge();
        _registered = false;

        var availability = await AvailabilityAsync();

        Assert.Equal([Dto("invoicing.connection_unavailable")], availability.Missing);
        Assert.Equal("scripted", availability.Provider!.Key);
    }

    [Fact]
    public async Task TheDraftIsShownEvenIfTheChargeCannotBeIssuedYet()
    {
        _charges.Charge = Charge([PreInvoice]);

        var availability = await AvailabilityAsync();
        var preview = await PreviewAsync();

        Assert.False(availability.Available);
        Assert.Equal([Dto(PreInvoice)], preview.Missing);
        Assert.Equal(1_787_866.67m, preview.Draft!.Total);
    }

    [Fact]
    public async Task ADifferenceOfOneCentIsAMismatch()
    {
        _charges.Charge = Charge();
        _provider.ProjectPreparation = _ => Ready(exemptBase: 1_613_333.32m);

        var availability = await AvailabilityAsync();
        var preview = await PreviewAsync();

        Assert.False(availability.Available);
        Assert.Equal([Dto("invoicing.invoice.totals_mismatch")], preview.Missing);
        Assert.Equal(new InvoiceTotalsMismatchDto(1_787_866.67m, 1_787_866.66m), preview.TotalsMismatch);
    }

    [Fact]
    public async Task AMismatchTheProviderSeesIsTheSameItem()
    {
        _charges.Charge = Charge();
        _provider.ProjectPreparation = _ => new InvoicePreparation.TotalsMismatch(1_787_866.67m, 1_787_000m);

        var preview = await PreviewAsync();

        Assert.Null(preview.Draft);
        Assert.Equal([Dto("invoicing.invoice.totals_mismatch")], preview.Missing);
        Assert.Equal(new InvoiceTotalsMismatchDto(1_787_866.67m, 1_787_000m), preview.TotalsMismatch);
    }

    [Fact]
    public async Task AvailabilityAndPreviewTellTheSameList()
    {
        _charges.Charge = Charge([PreInvoice]);
        _provider.ProjectPreparation = _ => new InvoicePreparation.NotReady([Variant]);

        var availability = await AvailabilityAsync();
        var preview = await PreviewAsync();

        Assert.Equal([Dto(PreInvoice), Dto(Variant)], availability.Missing);
        Assert.Equal(availability.Missing, preview.Missing);
    }

    // Tarjeta 731: alguien anula el cobro después de leído. El armado sale de la foto, así que no hay un descuadre falso.
    [Fact]
    public async Task AChargeVoidedAfterItWasReadIsStillOneSnapshot()
    {
        _charges.Charge = Charge();
        _charges.Later = Charge([new InvoiceMissing("projects.charge.voided", null, null)], canBePrepared: false) with { Lines = [] };
        _provider.ProjectPreparation = request => new InvoicePreparation.Ready(
            [
                new PreparedInvoice(
                    InvoiceKind.ProjectCharge, "{}", 0m, [],
                    new PreparedInvoiceDetail(
                        [.. request.Charge.Lines.Select(line => new PreparedInvoiceLine(
                            line.Description, 1m, line.Base, line.TaxPercentage, line.TaxAmount))],
                        [],
                        string.Empty)),
            ],
            OrderVersion: 3);

        var preview = await PreviewAsync();

        Assert.Equal(1_787_866.67m, preview.Draft!.Total);
        Assert.Null(preview.TotalsMismatch);
        Assert.Empty(preview.Missing);
        Assert.Equal(1, _charges.Reads);
    }

    [Fact]
    public async Task AnInvoicedChargeIsNotPrepared()
    {
        _charges.Charge = Charge([new InvoiceMissing("projects.charge.invoiced", null, null)], canBePrepared: false);
        _assigned = false;
        _provider.ProjectPreparation = _ => throw new InvalidOperationException("The provider must not be asked.");

        var preview = await PreviewAsync();

        Assert.Equal([Dto("projects.charge.invoiced")], preview.Missing);
        Assert.Null(preview.Draft);
    }

    private sealed class ChargeSource : IInvoicingProjectCharges
    {
        public InvoicingProjectCharge Charge { get; set; } = null!;

        /// <summary>Lo que se lee desde la segunda lectura, como si alguien hubiera cambiado el cobro en medio.</summary>
        public InvoicingProjectCharge? Later { get; set; }

        public int Reads { get; private set; }

        public Task<InvoicingProjectCharge> GetAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
            Task.FromResult(++Reads > 1 && Later is { } later ? later : Charge);

        public Task EnsureAccessAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long> GetVersionAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsConfirmedAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsMarkedInvoicedAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task EnsureCanReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task MarkInvoicedAsync(
            InvoicingProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
