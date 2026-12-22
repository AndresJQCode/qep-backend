using Bootstrapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Store.Application;
using Modules.Store.Domain;
using StoreOrderFreight = Modules.Store.Application.StoreOrderFreight;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Revisión final, M-3: el motor de pedidos puede fallar por su configuración (una tasa de IVA, el redondeo) y el visitante sólo ve
/// «una línea no está disponible». Sin la excepción original ni un log, eso es indiagnosticable.
/// </summary>
public sealed class StoreOrdersAdapterTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AQuotationEngineRejectionKeepsTheOriginalAsTheInnerExceptionAndLogsItsCode()
    {
        var original = new QuotationsDomainException("quotation.tax.rate_missing", "No tax rate");
        var logger = new RecordingLogger();
        var adapter = Adapter(new ThrowingGateway(original), logger);

        var error = await Assert.ThrowsAsync<StoreDomainException>(
            () => adapter.QuoteAsync(TenantId, "COP", StorePricingMode.RetailOnly, [(Guid.NewGuid(), 2)], null, Ct));

        Assert.Equal(StoreErrorCodes.LineUnavailable, error.Code);
        Assert.Same(original, error.InnerException);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("quotation.tax.rate_missing", entry.Message, StringComparison.Ordinal);
        Assert.Contains(TenantId.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("No tax rate", entry.Message, StringComparison.Ordinal);
    }

    // El visitante anónimo tampoco ve quotation.* al crear el pedido: la tienda ya no lo toma un asesor.
    [Fact]
    public async Task AQuotationEngineRejectionOnCreateBecomesLineUnavailableAndLogsItsCode()
    {
        var original = new QuotationsDomainException("quotation.item.product_inactive", "Product is inactive");
        var logger = new RecordingLogger();
        var adapter = Adapter(new ThrowingGateway(original), logger);

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => adapter.CreateAsync(Draft(), Ct));

        Assert.Equal(StoreErrorCodes.LineUnavailable, error.Code);
        Assert.Same(original, error.InnerException);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("quotation.item.product_inactive", entry.Message, StringComparison.Ordinal);
        Assert.Contains(TenantId.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Product is inactive", entry.Message, StringComparison.Ordinal);
    }

    // La tienda vuelve a resolver al cliente cuando el motor dice que el suyo ya no sirve (fusión en medio); con cualquier otro rechazo, no.
    [Theory]
    [InlineData("order.order.client_not_found", true)]
    [InlineData("order.order.client_inactive", true)]
    [InlineData("quotation.item.product_inactive", false)]
    public async Task ARejectionOfTheCustomerOnCreateIsMarkedForANewResolution(string engineCode, bool customerUnavailable)
    {
        var adapter = Adapter(new ThrowingGateway(new QuotationsDomainException(engineCode, "Rejected")), new RecordingLogger());

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => adapter.CreateAsync(Draft(), Ct));

        Assert.Equal(StoreErrorCodes.LineUnavailable, error.Code);
        Assert.Equal(customerUnavailable, error.CustomerUnavailable);
    }

    [Fact]
    public async Task CreateHandsTheBuyerAccountToTheGateway()
    {
        var account = Guid.CreateVersion7();
        var gateway = new RecordingGateway();
        var adapter = Adapter(gateway, new RecordingLogger());

        await adapter.CreateAsync(Draft() with { BuyerAccountId = account }, Ct);
        await adapter.CreateAsync(Draft(), Ct);

        Assert.Equal([account, null], gateway.Drafts.Select(draft => draft.BuyerAccountId));
    }

    [Fact]
    public async Task CreateHandsThePaymentToTheGatewayAndReturnsIt()
    {
        var gateway = new RecordingGateway();
        var adapter = Adapter(gateway, new RecordingLogger());
        var cashOnDelivery = Draft() with { CashOnDelivery = true };

        var created = await adapter.CreateAsync(cashOnDelivery, Ct);
        await adapter.CreateAsync(Draft() with { PaymentMethod = "Transferencia" }, Ct);

        Assert.Equal(
            [(PaymentMode.CashOnDelivery, null), (PaymentMode.Prepaid, "Transferencia")],
            gateway.Drafts.Select(draft => (draft.PaymentMode, draft.PaymentMethod)));
        Assert.Equal(
            new Modules.Store.Application.StoreOrderPayment(
                true, null, cashOnDelivery.BillingAccount.CompanyId, "Bancolombia", "7542"),
            created.Payment);
    }

    [Fact]
    public async Task TheQuoteHandsTheFreightToTheGatewayAndReturnsTheShippingAmount()
    {
        var gateway = new RecordingGateway();
        var adapter = Adapter(gateway, new RecordingLogger());

        var view = await adapter.QuoteAsync(
            TenantId, "COP", StorePricingMode.RetailOnly, [(Guid.NewGuid(), 2)], new StoreOrderFreight(12_000m, 0), Ct);

        Assert.Equal(
            new Modules.Quotations.Application.StoreOrderFreight(12_000m, 0), Assert.Single(gateway.Quotes).Freight);
        Assert.Equal(12_345m, view.ShippingAmount);
    }

    [Fact]
    public async Task CreateHandsTheFreightToTheGateway()
    {
        var gateway = new RecordingGateway();
        var adapter = Adapter(gateway, new RecordingLogger());

        await adapter.CreateAsync(Draft() with { Freight = new StoreOrderFreight(12_000m, 19) }, Ct);
        await adapter.CreateAsync(Draft(), Ct);

        Assert.Equal(
            [new Modules.Quotations.Application.StoreOrderFreight(12_000m, 19), null],
            gateway.Drafts.Select(draft => draft.Freight));
    }

    [Fact]
    public async Task CreateHandsThePickupToTheGatewayAndReturnsTheCopy()
    {
        var gateway = new RecordingGateway();
        var adapter = Adapter(gateway, new RecordingLogger());
        var point = new Modules.Store.Application.StoreOrderPickupPoint(
            "Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00");

        var created = await adapter.CreateAsync(Draft() with { IsStorePickup = true, PickupPoint = point }, Ct);
        var home = await adapter.CreateAsync(Draft(), Ct);

        Assert.Equal(
            [
                (true, new Modules.Quotations.Application.StoreOrderPickupPoint(
                    "Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00")),
                (false, null),
            ],
            gateway.Drafts.Select(draft => (draft.IsStorePickup, draft.PickupPoint)));
        Assert.Equal(point, created.PickupPoint);
        Assert.Null(home.PickupPoint);
    }

    private static Modules.Store.Application.StoreOrderDraft Draft()
    {
        var party = new StoreOrderPartyInput(
            "Ana Pérez", "+573001112233", "ana@example.com", "Calle 1 # 2-3", "CO", Guid.NewGuid(), Guid.NewGuid(), null,
            "CC", "1020304050");
        return new Modules.Store.Application.StoreOrderDraft(
            TenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            IsRetail: true,
            new StoreBillingAccount(Guid.NewGuid(), "Bancolombia", "7542", "COP"),
            party,
            party,
            BillingVatSurplus: false,
            [new StoreOrderLineInput(Guid.NewGuid(), 2m)],
            Notes: null);
    }

    private static StoreOrdersAdapter Adapter(IStoreOrderGateway gateway, ILogger<StoreOrdersAdapter> logger)
    {
        var services = new ServiceCollection().AddScoped(_ => gateway).BuildServiceProvider();
        return new StoreOrdersAdapter(services.GetRequiredService<IServiceScopeFactory>(), logger);
    }

    private sealed class ThrowingGateway(Exception error) : IStoreOrderGateway
    {
        public Task<StoreQuote> QuoteAsync(StoreQuoteRequest request, CancellationToken cancellationToken) => throw error;

        public Task<StoreOrderResult> CreateAsync(Modules.Quotations.Application.StoreOrderDraft draft, CancellationToken cancellationToken) =>
            throw error;

        public Task<StoreOrderResult?> FindExistingAsync(Guid tenantId, Guid clientRequestId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountStoreOrdersSinceAsync(Guid tenantId, DateTimeOffset since, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingGateway : IStoreOrderGateway
    {
        public List<Modules.Quotations.Application.StoreOrderDraft> Drafts { get; } = [];

        public List<StoreQuoteRequest> Quotes { get; } = [];

        // El flete que devuelve el motor no es el pedido: la tienda muestra el del motor.
        public Task<StoreQuote> QuoteAsync(StoreQuoteRequest request, CancellationToken cancellationToken)
        {
            Quotes.Add(request);
            return Task.FromResult(new StoreQuote(request.Currency, [], 0m, 0m, 0m, 12_345m, FreightAmount: 12_345m));
        }

        public Task<StoreOrderResult> CreateAsync(Modules.Quotations.Application.StoreOrderDraft draft, CancellationToken cancellationToken)
        {
            Drafts.Add(draft);
            return Task.FromResult(new StoreOrderResult(
                Guid.CreateVersion7(), "PED-0001", 1m, "COP", draft.ClientId, draft.AdvisorMembershipId, AlreadyExisted: false,
                new Modules.Quotations.Application.StoreOrderPayment(
                    draft.PaymentMode == PaymentMode.CashOnDelivery, draft.PaymentMethod, draft.BillingAccount.CompanyId,
                    draft.BillingAccount.BankName, draft.BillingAccount.AccountNumber),
                PickupPoint: draft.PickupPoint));
        }

        public Task<StoreOrderResult?> FindExistingAsync(Guid tenantId, Guid clientRequestId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountStoreOrdersSinceAsync(Guid tenantId, DateTimeOffset since, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingLogger : ILogger<StoreOrdersAdapter>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
