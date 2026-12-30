using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.RichText;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// «Descargar PDF» del pedido (spec 2026-11-16): el mismo documento que sale por WhatsApp, entregado como
/// enlace firmado. A diferencia de la cotización no hay caché, así que lo que se fija es quién puede, qué
/// pedido y con qué nombre llega el archivo.
/// </summary>
public sealed class ExportOrderPdfHandlerTests
{
    private const string DownloadUrl = "https://r2.example.com/ped.pdf?X-Amz-Signature=abc";

    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExportRendersTheOrderAndReturnsTheSignedUrl()
    {
        var harness = NewHarness();

        var result = await harness.Handler.HandleAsync(
            new ExportOrderPdfCommand(TenantId, harness.Order.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal(DownloadUrl, result.Url);
        Assert.Equal(Now, result.GeneratedAt);
        Assert.Equal(1, harness.Renderer.Calls);
        Assert.Equal([harness.Order.Id], harness.Storage.SavedOrders);
    }

    // El archivo llega con el número del pedido, no con la clave opaca del bucket.
    [Fact]
    public async Task TheDownloadIsNamedAfterTheOrder()
    {
        var harness = NewHarness();

        await harness.Handler.HandleAsync(
            new ExportOrderPdfCommand(TenantId, harness.Order.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal($"Pedido-{harness.Order.OrderNumber}.pdf", harness.Storage.RequestedFileName);
    }

    // La parte colombiana guarda sólo el id de su ciudad: el nombre lo pone Geography al generar.
    [Fact]
    public async Task TheOwnPartiesPrintTheNameOfTheirCity()
    {
        var medellin = Guid.CreateVersion7();
        var cali = Guid.CreateVersion7();
        var parties = QuotationParties.Empty with
        {
            BillingVatSurplus = false,
            Billing = Party("Carrera 7 # 8-9", cali) with
            {
                IdentificationNumber = "1020304050",
                IdentificationType = PartyIdentificationType.Cc,
                PersonType = PartyPersonType.Natural,
            },
            Shipping = Party("Calle 10 # 20-30", medellin),
        };
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string> { [medellin] = "Medellín", [cali] = "Cali" });
        var harness = NewHarness(parties: parties, geography: geography);

        await harness.Handler.HandleAsync(
            new ExportOrderPdfCommand(TenantId, harness.Order.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal("Carrera 7 # 8-9, Cali", harness.Renderer.Last!.Billing.Location);
        Assert.Equal("Calle 10 # 20-30, Medellín", harness.Renderer.Last.Shipping.Location);
        Assert.Equal(1, geography.FindCityNamesCalls);
    }

    private static QuotationPartyDetails Party(string address, Guid cityId) => new()
    {
        Name = "Ana Ruiz",
        Phone = "3109998877",
        Email = "ana@ejemplo.co",
        Address = address,
        DepartmentId = Guid.CreateVersion7(),
        CityId = cityId,
    };

    // Descargar es leer: un pedido anulado sigue siendo el registro de lo acordado. El envío sí lo frena.
    [Fact]
    public async Task ACancelledOrderCanBeDownloaded()
    {
        var harness = NewHarness(cancelled: true);

        var result = await harness.Handler.HandleAsync(
            new ExportOrderPdfCommand(TenantId, harness.Order.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal(DownloadUrl, result.Url);
    }

    [Fact]
    public async Task WithoutOrderReadItIsForbiddenAndNothingIsRendered()
    {
        var harness = NewHarness(
            executionContext: new StubExecutionContext(SubjectId, TenantId, OrdersPermissions.OrderRead));

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            harness.Handler.HandleAsync(
                new ExportOrderPdfCommand(TenantId, harness.Order.Id.Value), TestContext.Current.CancellationToken));

        Assert.Equal(0, harness.Renderer.Calls);
    }

    [Fact]
    public async Task AnUnknownOrderIsNotFound()
    {
        var harness = NewHarness();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            harness.Handler.HandleAsync(
                new ExportOrderPdfCommand(TenantId, Guid.CreateVersion7()), TestContext.Current.CancellationToken));

        Assert.Equal("order.order.not_found", error.Code);
        Assert.Equal(0, harness.Renderer.Calls);
    }

    private sealed record Harness(
        ExportOrderPdfHandler Handler,
        Order Order,
        CountingPdfRenderer Renderer,
        RecordingPdfStorage Storage);

    private static Harness NewHarness(
        bool cancelled = false,
        IExecutionContext? executionContext = null,
        QuotationParties? parties = null,
        StubQuotationGeographyLookup? geography = null)
    {
        geography ??= new StubQuotationGeographyLookup(new Dictionary<Guid, string>());
        var order = OrderBuilders.Pending(TenantId, AdvisorId, Now.AddDays(-1), clientId: ClientId, parties: parties);
        if (cancelled)
        {
            order.Cancel(AdvisorId, "El cliente desistió", Now.AddHours(-1));
        }

        var customers = new StubQuotationCustomerLookup(new QuotationCustomerRef(
            ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
            "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false));
        var renderer = new CountingPdfRenderer();
        var storage = new RecordingPdfStorage(DownloadUrl);

        var handler = new ExportOrderPdfHandler(
            new StubOrderListRepository(order),
            new StubQuotationRepository(AnyQuotation()),
            new OrderResponseComposer(
                customers,
                new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
                new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>()),
                new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
                new StubQuotationWithholdingLookup(),
                geography,
                new StubQuotationBuyerAccountLookup(),
                new FixedTenantClock(Now),
                new StubTenantDirectory(),
                new StubOrderAvailableQuantityLookup(null)),
            new OrderPdfProvider(
                renderer, storage, new FixedTenantClock(Now), new StubQuotationLogoLookup(),
                new StubTenantDirectory(), new StubPdfContentStore(), new RichTextHtmlReader(), geography),
            storage,
            executionContext ?? new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now));

        return new Harness(handler, order, renderer, storage);
    }

    // El doble de IQuotationRepository exige una cotización; el pedido de estas pruebas es manual,
    // así que nunca se consulta.
    private static Quotation AnyQuotation() =>
        Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, AdvisorId, new DateOnly(2026, 11, 30),
            paymentMethod: null, notes: null, QuotationParties.Empty, billingAccount: null, defaultCurrency: "COP",
            customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None, AdvisorId, Now);
}
