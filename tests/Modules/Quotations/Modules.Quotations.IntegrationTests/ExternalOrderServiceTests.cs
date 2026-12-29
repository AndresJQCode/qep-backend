using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Spec 2026-10-15 §5.4: el puerto con el que una integración (Shopify) crea pedidos sin sesión HTTP.
/// Las líneas llegan preciadas y el cliente puede estar incompleto; el estado de pago que avisa la plataforma
/// sólo manda mientras el pedido no tenga comprobantes propios.</summary>
public sealed class ExternalOrderServiceTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    // Spec 2026-10-27 §4, decisión del owner: un pedido de una integración se precia con el valor por defecto de su
    // moneda aunque el tenant haya configurado otra regla.
    [Fact]
    public async Task AShopifyOrderIgnoresTheTenantRule()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, TenancyPermissions.SettingsUpdate]);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(
            client, tenantId, prices: new Dictionary<string, decimal> { ["COP"] = 50_000m, ["USD"] = 13.19m });
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId, currency: "USD");
        var advisorId = await OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        (await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/settings/price-rounding",
            new
            {
                currencies = new[]
                {
                    new { currency = "COP", decimals = 0, mode = "Nearest" },
                    new { currency = "USD", decimals = 2, mode = "Up" },
                    new { currency = "EUR", decimals = 2, mode = "Nearest" },
                },
            },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        ExternalOrderResult result;
        using (var scope = factory.Services.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            result = await writer.CreateAsync(
                new ExternalOrderDraft(
                    tenantId, OrderSource.Shopify, "#1002", customerId, advisorId, "shopify_payments",
                    "Shopify #1002", null,
                    new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new ExternalOrderLine(productId, productId, 10m, 13.19m, 15m, 0)],
                    OrderPaymentStatus.FullPaymentReceived,
                    DateTimeOffset.UtcNow),
                TestContext.Current.CancellationToken);
        }

        // Al más cercano: 13,19 × 0,85 = 11,2115 → 11,21 → 112,10. Con la regla del tenant (2, Up) serían 112,20.
        Assert.Equal(112.10m, result.Total);
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{result.OrderId}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal(11.21m, detail.Items.Single().DiscountedUnitPrice);
    }

    [Fact]
    public async Task CreatesAnOrderForAnIncompleteCustomerAndPublishesOrderCreated()
    {
        var database = sharedHost.Database;
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var incompleteId = await CreateActiveCustomerAsync(client, tenantId);
        await IncompleteCustomerQuotationApiTests.MarkIncompleteAsync(database.GetConnectionString(), incompleteId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await OwnerMembershipIdAsync(factory, tenantId, ownerUserId);

        ExternalOrderResult result;
        using (var scope = factory.Services.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            result = await writer.CreateAsync(
                new ExternalOrderDraft(
                    tenantId, OrderSource.Shopify, "#1001", incompleteId, advisorId, "shopify_payments",
                    "Shopify #1001", null,
                    new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new ExternalOrderLine(productId, productId, 2m, 11_900m, 0m, 19)],
                    OrderPaymentStatus.FullPaymentReceived,
                    DateTimeOffset.UtcNow),
                TestContext.Current.CancellationToken);
        }

        Assert.StartsWith("PED-", result.OrderNumber, StringComparison.Ordinal);
        Assert.Equal(23_800m, result.Total);
        Assert.Equal("COP", result.Currency);
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{result.OrderId}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal(
            ("Shopify", "#1001", "FullPaymentReceived", "Open"),
            (detail.Order.Source, detail.Order.ExternalReference, detail.Order.PaymentStatus, detail.Order.Status));
        Assert.Equal(incompleteId, detail.Order.ClientId);
        Assert.Equal(advisorId, detail.Order.AdvisorId);
        Assert.Equal("Created", Assert.Single(detail.History).EventType);
        var created = Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.created.v1"));
        using var payload = JsonDocument.Parse(created.PayloadJson);
        Assert.Equal("Shopify", payload.RootElement.GetProperty("source").GetString());
        // La auditoría la firma la integración, no una persona.
        var audit = Assert.Single(
            await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"),
            message => message.PayloadJson.Contains("quotation.order.created", StringComparison.Ordinal));
        using var auditPayload = JsonDocument.Parse(audit.PayloadJson);
        Assert.Equal("Integration", auditPayload.RootElement.GetProperty("actorType").GetString());
    }

    [Fact]
    public async Task SyncPaymentStatusChangesAnOrderWithoutProofsAndIsRejectedWithThem()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        // Con un comprobante: el estado lo gobiernan los comprobantes.
        var withProofNumber = await OrderApiTests.ConvertOneAsync(client, factory, tenantId, clientId, productId);
        var page = await client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(tenantId)}?orderNumber={withProofNumber}", TestContext.Current.CancellationToken);
        var withProofId = Assert.Single(page!.Items).Id;

        using var scope = factory.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var external = await writer.CreateAsync(
            new ExternalOrderDraft(
                tenantId, OrderSource.Shopify, "#1002", clientId, advisorId, null, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new ExternalOrderLine(productId, productId, 1m, 11_900m, 0m, 19)],
                OrderPaymentStatus.PaymentPending,
                DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken);

        await writer.SyncPaymentStatusAsync(
            tenantId, external.OrderId, OrderPaymentStatus.FullPaymentReceived, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            writer.SyncPaymentStatusAsync(
                tenantId, withProofId, OrderPaymentStatus.PaymentPending, TestContext.Current.CancellationToken));

        Assert.Equal("order.order.payment_has_proofs", error.Code);
        var synced = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{external.OrderId}", TestContext.Current.CancellationToken);
        Assert.Equal("FullPaymentReceived", synced!.Order.PaymentStatus);
        // Spec 2026-11-10 §3.2: el pedido con comprobante igual al total queda «Por verificar», calculado por el
        // sistema; la sincronización rechazada no lo tocó.
        var untouched = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{withProofId}", TestContext.Current.CancellationToken);
        Assert.Equal("PendingVerification", untouched!.Order.PaymentStatus);
    }

    [Fact]
    public async Task CancelLeavesTheOrderCancelledWithItsHistoryAndEvent()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await OwnerMembershipIdAsync(factory, tenantId, ownerUserId);

        using var scope = factory.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var external = await writer.CreateAsync(
            new ExternalOrderDraft(
                tenantId, OrderSource.Shopify, "#1003", clientId, advisorId, null, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new ExternalOrderLine(productId, productId, 1m, 11_900m, 0m, 19)],
                OrderPaymentStatus.PaymentPending,
                DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken);

        await writer.CancelAsync(
            tenantId, external.OrderId, advisorId, "Cancelado en Shopify", TestContext.Current.CancellationToken);

        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{external.OrderId}", TestContext.Current.CancellationToken);
        Assert.Equal(("Cancelled", "Cancelado en Shopify"), (detail!.Order.Status, detail.Order.CancellationReason));
        Assert.Contains(detail.History, entry => entry.EventType == "Cancelled");
        Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.cancelled.v1"));
    }

    // Spec 2026-11-10 §3.1 (owner): la anulación que llega de Shopify gana sobre preparado y archivado, conserva la
    // marca de preparado y el historial avisa que hay un paquete que recuperar.
    [Fact]
    public async Task ShopifyCancelWinsOverAPreparedArchivedOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#4001"));
        await PostOrderActionAsync(setup, order.OrderId, "prepare");
        await PostOrderActionAsync(setup, order.OrderId, "archive");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CancelAsync(
                setup.TenantId, order.OrderId, setup.AdvisorId, "Cancelado en Shopify", TestContext.Current.CancellationToken);
        }

        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{order.OrderId}", TestContext.Current.CancellationToken);
        Assert.Equal(("Cancelled", "Prepared"), (detail!.Order.Status, detail.Order.FulfillmentStatus));
        Assert.Contains(
            detail.History,
            entry => entry.EventType == "Cancelled"
                && entry.Details == "Anulado con el pedido ya preparado: Cancelado en Shopify. Hay un paquete despachado que recuperar.");
        Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.cancelled.v1"));
    }

    // Inventario básico: la anulación de la plataforma marca fromPlatform (el stock ya descontado no vuelve solo) y lleva la
    // versión que dejó la mutación.
    [Fact]
    public async Task PlatformCancelSetsFromPlatform()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#4003"));
        await PostOrderActionAsync(setup, order.OrderId, "prepare");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CancelAsync(
                setup.TenantId, order.OrderId, setup.AdvisorId, "Cancelado en Shopify", TestContext.Current.CancellationToken);
        }

        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{order.OrderId}", TestContext.Current.CancellationToken);
        var messages = await OutboxMessagesAsync(factory, "quotations.order.cancelled.v1");
        using var json = JsonDocument.Parse(Assert.Single(messages).PayloadJson);
        Assert.True(json.RootElement.GetProperty("fromPlatform").GetBoolean());
        Assert.Equal(detail!.Order.Version, json.RootElement.GetProperty("version").GetInt64());
    }

    // Facturado sigue frenando la anulación de la plataforma: ShopifyOrderWriter lo traduce a AlreadyInvoiced.
    [Fact]
    public async Task ShopifyCancelStillStopsAtTheInvoice()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#4002"));
        await ExecuteOnOrderAsync(database, "UPDATE quotations.orders SET invoiced_at = now() WHERE id = @id", order.OrderId);

        await using var scope = factory.Services.CreateAsyncScope();
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CancelAsync(
                setup.TenantId, order.OrderId, setup.AdvisorId, "Cancelado en Shopify", TestContext.Current.CancellationToken));

        Assert.Equal("order.order.already_invoiced", error.Code);
    }

    // Spec 2026-11-10 §3.2 y §3.5 (owner): el pago de la plataforma también llega a un pedido preparado, y si el tenant
    // archiva automáticamente, quedar pagado y preparado lo archiva, con su historial y su auditoría.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShopifyPaymentSyncOnAPreparedOrderHonorsTheAutoArchiveSetting(bool autoArchive)
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(
            factory, [.. ManagerPermissions, TenancyPermissions.SettingsRead, TenancyPermissions.SettingsUpdate]);
        using var _ = setup.Client;
        (await setup.Client.PutAsJsonAsync(
            $"/api/v1/tenants/{setup.TenantId}/orders-settings",
            new { requirePaymentProofToMarkPaid = false, requireFullPaymentToInvoice = true, autoArchive },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var order = await CreateAsync(factory, Draft(setup, "#4003"));
        await PostOrderActionAsync(setup, order.OrderId, "prepare");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().SyncPaymentStatusAsync(
                setup.TenantId, order.OrderId, OrderPaymentStatus.FullPaymentReceived, TestContext.Current.CancellationToken);
        }

        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{order.OrderId}", TestContext.Current.CancellationToken);
        Assert.Equal(
            (autoArchive ? "Archived" : "Open", "FullPaymentReceived", "Prepared"),
            (detail!.Order.Status, detail.Order.PaymentStatus, detail.Order.FulfillmentStatus));
        var archivedEntries = detail.History
            .Where(entry => entry.EventType == "Archived"
                && entry.Details == "Archivado automáticamente: quedó pagado y preparado.")
            .ToArray();
        var archivedAudits = (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains("\"quotation.order.archived\"", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(autoArchive ? 1 : 0, archivedEntries.Length);
        Assert.Equal(autoArchive ? 1 : 0, archivedAudits.Length);
        if (autoArchive)
        {
            // Lo archivó la plataforma, no una persona.
            Assert.Null(detail.Order.ArchivedBy);
            using var auditPayload = JsonDocument.Parse(archivedAudits[0].PayloadJson);
            Assert.Equal("Integration", auditPayload.RootElement.GetProperty("actorType").GetString());
        }
    }

    private static async Task PostOrderActionAsync(ExternalSetup setup, Guid orderId, string action)
    {
        var response = await setup.Client.PostAsync(
            $"{OrdersUrl(setup.TenantId)}/{orderId}/{action}", content: null, TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    // Spec de Shopify §6.2 y flete §10: el envío que cobró la tienda entra con el pedido y suma al total.
    [Fact]
    public async Task CreateAsyncWithShippingPersistsShippingAndTotals()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var shipping = new ShippingDetails(null, null, FreightChargeMode.Charged, 15_000m, 19);

        var result = await CreateAsync(factory, Draft(setup, "#2001", shipping: shipping));

        Assert.False(result.AlreadyExisted);
        Assert.Equal(23_800m + 15_000m, result.Total);
        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{result.OrderId}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal(
            ("Charged", 15_000m, 19, "Prepaid"),
            (detail.Order.Shipping.ChargeMode, detail.Order.Shipping.FreightAmount,
                detail.Order.Shipping.FreightTaxPercentage, detail.Order.PaymentMode));
        Assert.Equal((12_605.04m, 2_394.96m), (detail.Order.FreightSubtotal, detail.Order.FreightTaxAmount));
        Assert.Equal(38_800m, detail.Order.Total);
    }

    // D-S23: el webhook y la conciliación, o un reintento tras una caída del worker, mandan el mismo pedido dos
    // veces. La segunda llamada devuelve el que ya existe y no escribe nada: ni otro evento ni otro historial.
    [Fact]
    public async Task CreateAsyncWithSameExternalKeyReturnsExistingOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;

        var first = await CreateAsync(factory, Draft(setup, "#2002", externalKey: "shop-1:order-2002"));
        var second = await CreateAsync(factory, Draft(setup, "#2002", externalKey: " shop-1:order-2002 "));

        Assert.False(first.AlreadyExisted);
        Assert.True(second.AlreadyExisted);
        Assert.Equal(
            (first.OrderId, first.OrderNumber, first.Total, first.NetTotal, first.Currency, first.ClientId),
            (second.OrderId, second.OrderNumber, second.Total, second.NetTotal, second.Currency, second.ClientId));
        // El cliente del pedido como quedó guardado: Shopify lo anota en su espejo aunque el reintento haya resuelto otro.
        Assert.Equal(setup.ClientId, first.ClientId);
        Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.created.v1"));
        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{first.OrderId}", TestContext.Current.CancellationToken);
        Assert.Single(detail!.History);
        Assert.Equal(1, await CountShopifyOrdersAsync(setup));
    }

    // La carrera que la búsqueda previa no cierra: las dos llamadas buscan antes de que alguna guarde. La cierra
    // el índice IX_orders_tenant_external_key, y la que pierde devuelve el pedido de la que ganó.
    [Fact]
    public async Task CreateAsyncConcurrentSameExternalKeyCreatesOneOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var draft = Draft(setup, "#2003", externalKey: "shop-1:order-2003");

        var results = await Task.WhenAll(CreateAsync(factory, draft), CreateAsync(factory, draft));

        Assert.Equal(results[0].OrderId, results[1].OrderId);
        Assert.Single(results, result => result.AlreadyExisted);
        Assert.Single(await OutboxMessagesAsync(factory, "quotations.order.created.v1"));
        Assert.Equal(1, await CountShopifyOrdersAsync(setup));
    }

    // La carrera de la clave externa, determinista: la búsqueda previa no ve el pedido que ya existe (como si la otra llamada hubiera
    // guardado justo después), así que el alta choca con IX_orders_tenant_external_key. El servicio descarta lo pendiente, relee
    // y devuelve el ganador, y la transacción deshecha devuelve el consecutivo: el próximo pedido no deja hueco.
    [Fact]
    public async Task CreateAsyncLosingTheIndexRaceDiscardsAndReturnsTheWinnerWithoutSkippingTheNumber()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var draft = Draft(setup, "#2007", externalKey: "shop-1:order-2007");
        var winner = await CreateAsync(factory, draft);

        ExternalOrderResult loser;
        BlindOnceOrderRepository blind;
        CountingUnitOfWork unitOfWork;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            blind = BlindOnceOrderRepository.Wrap(scope.ServiceProvider.GetRequiredService<IOrderRepository>());
            unitOfWork = new CountingUnitOfWork(scope.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>());
            var service = ActivatorUtilities.CreateInstance<ExternalOrderService>(scope.ServiceProvider, (IOrderRepository)blind, (IQuotationsUnitOfWork)unitOfWork);
            loser = await service.CreateAsync(draft, TestContext.Current.CancellationToken);
        }

        var next = await CreateAsync(factory, Draft(setup, "#2008", externalKey: "shop-1:order-2008"));

        Assert.True(loser.AlreadyExisted);
        Assert.Equal((winner.OrderId, winner.OrderNumber, winner.ClientId), (loser.OrderId, loser.OrderNumber, loser.ClientId));
        Assert.Equal((1, 2), (unitOfWork.Discards, blind.ExternalKeyLookups));
        Assert.Equal(Sequence(winner.OrderNumber) + 1, Sequence(next.OrderNumber));
        Assert.Equal(2, (await OutboxMessagesAsync(factory, "quotations.order.created.v1")).Count);
        Assert.Equal(2, await CountShopifyOrdersAsync(setup));
    }

    // La clave es por tenant (D-S23, índice (tenant_id, source, external_key)): la misma tienda enlazada a dos tenants crea un
    // pedido en cada uno.
    [Fact]
    public async Task CreateAsyncSameExternalKeyInAnotherTenantCreatesItsOwnOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var other = await ArrangeAsync(factory);
        using var __ = other.Client;

        var first = await CreateAsync(factory, Draft(setup, "#2009", externalKey: "shop-1:order-2009"));
        var second = await CreateAsync(factory, Draft(other, "#2009", externalKey: "shop-1:order-2009"));

        Assert.Equal((false, false), (first.AlreadyExisted, second.AlreadyExisted));
        Assert.NotEqual(first.OrderId, second.OrderId);
        Assert.Equal((1, 1), (await CountShopifyOrdersAsync(setup), await CountShopifyOrdersAsync(other)));
    }

    private static int Sequence(string orderNumber) =>
        int.Parse(new string(orderNumber.Reverse().TakeWhile(char.IsAsciiDigit).Reverse().ToArray()), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Delega todo en el repositorio real, salvo la primera búsqueda por clave externa, que no encuentra nada: la
    /// carrera que la búsqueda previa no puede cerrar, sin depender del reloj.</summary>
    public class BlindOnceOrderRepository : System.Reflection.DispatchProxy
    {
        private IOrderRepository inner = null!;

        public int ExternalKeyLookups { get; private set; }

        public static BlindOnceOrderRepository Wrap(IOrderRepository inner)
        {
            var proxy = Create<IOrderRepository, BlindOnceOrderRepository>();
            var blind = (BlindOnceOrderRepository)(object)proxy;
            blind.inner = inner;
            return blind;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IOrderRepository.FindByExternalKeyAsync) && ++ExternalKeyLookups == 1)
            {
                return Task.FromResult<Order?>(null);
            }

            return targetMethod.Invoke(inner, args);
        }
    }

    private sealed class CountingUnitOfWork(IQuotationsUnitOfWork inner) : IQuotationsUnitOfWork
    {
        public int Discards { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => inner.SaveChangesAsync(cancellationToken);

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            inner.BeginTransactionAsync(cancellationToken);

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            inner.HoldCustomerReferenceAsync(tenantId, customerId, cancellationToken);

        public void DiscardPendingChanges()
        {
            Discards++;
            inner.DiscardPendingChanges();
        }
    }

    // Spec de Shopify §6.3: antes de ignorar una fila en espera que se canceló, el espejo pregunta si el pedido ya existe con su
    // clave. Sólo lee, y sólo dentro del tenant y del origen: la misma clave en otro tenant no es este pedido.
    [Fact]
    public async Task FindByExternalKeyAsyncReturnsTheOrderOnlyInItsTenantAndSource()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var other = await ArrangeAsync(factory);
        using var __ = other.Client;
        var created = await CreateAsync(factory, Draft(setup, "#2006", externalKey: "shop-1:order-2006"));

        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var ct = TestContext.Current.CancellationToken;
        var found = await writer.FindByExternalKeyAsync(setup.TenantId, OrderSource.Shopify, " shop-1:order-2006 ", ct);
        var otherTenant = await writer.FindByExternalKeyAsync(other.TenantId, OrderSource.Shopify, "shop-1:order-2006", ct);
        var otherSource = await writer.FindByExternalKeyAsync(setup.TenantId, OrderSource.Manual, "shop-1:order-2006", ct);

        Assert.NotNull(found);
        Assert.Equal(
            (created.OrderId, created.OrderNumber, created.Total, created.ClientId, true),
            (found.OrderId, found.OrderNumber, found.Total, found.ClientId, found.AlreadyExisted));
        Assert.Null(otherTenant);
        Assert.Null(otherSource);
    }

    // §6.2.5: la pantalla ofrece «Reconocer este nombre» sin leer el espejo de Shopify.
    [Fact]
    public async Task GetOrderExposesExternalShippingTitle()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;

        var withTitle = await CreateAsync(factory, Draft(setup, "#2004", externalShippingTitle: "Envío exprés"));
        var withoutTitle = await CreateAsync(factory, Draft(setup, "#2005"));

        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{withTitle.OrderId}", TestContext.Current.CancellationToken);
        Assert.Equal("Envío exprés", detail!.Order.Shipping.ExternalShippingTitle);
        var plain = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{withoutTitle.OrderId}", TestContext.Current.CancellationToken);
        Assert.Null(plain!.Order.Shipping.ExternalShippingTitle);
    }

    // Spec 2026-10-26 §4.4 y §4.6: la parte de envío de un pedido externo y su ciudad corregible.
    private const string RawAddressPrefix = "Dirección de envío de Shopify:";

    private static readonly Guid DepartmentId = Guid.CreateVersion7();
    private static readonly Guid CityA = Guid.CreateVersion7();
    private static readonly Guid CityB = Guid.CreateVersion7();

    private static ExternalShippingParty Party(Guid? cityId = null) =>
        new("Ana Pérez", "3001112233", "ana@correo.co", "Cra 5 # 1-2", DepartmentId, cityId ?? CityA);

    private static QuotationPartiesRequest PartiesRequest(ExternalShippingParty party) =>
        new(null, new QuotationPartyRequest(
            party.Name, null, party.Phone, party.Email, party.Address, party.DepartmentId, party.CityId));

    private static async Task<(string? Phone, Guid? CityId, string? Notes)> ReadShippingAsync(
        PooledDatabase database, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT p.phone, p.city_id, o.notes FROM quotations.orders o "
            + "LEFT JOIN quotations.order_parties p ON p.order_id = o.id AND p.role = 'Shipping' WHERE o.id = @id",
            connection);
        command.Parameters.AddWithValue("id", orderId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return (
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    [Fact]
    public async Task AttachShippingPersistsThePartyAndTheNotes()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(
            factory, Draft(setup, "#3001", notes: $"Shopify #3001\n{RawAddressPrefix} Cra 5, CALLI"));

        ExternalShippingOutcome outcome;
        ExternalShippingOutcome again;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            outcome = await writer.AttachShippingAsync(
                setup.TenantId, order.OrderId, Party(), RawAddressPrefix, [CityA], TestContext.Current.CancellationToken);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            again = await writer.AttachShippingAsync(
                setup.TenantId, order.OrderId, Party(), RawAddressPrefix, [CityA], TestContext.Current.CancellationToken);
        }

        Assert.Equal(ExternalShippingOutcomeKind.Applied, outcome.Kind);
        Assert.Equal(Party(), outcome.Party);
        Assert.Equal(ExternalShippingOutcomeKind.AlreadyApplied, again.Kind);
        Assert.Equal(Party(), again.Party);
        Assert.Equal(("3001112233", (Guid?)CityA, "Shopify #3001"), await ReadShippingAsync(database, order.OrderId));
    }

    // D-C12 (ruling P9): lo que lee el recorrido de la historia previa, sólo lectura: estado, recoger en tienda, la parte de envío y las
    // notas tal cual; null si el pedido no existe en ese tenant.
    [Fact]
    public async Task FindShippingStateReadsTheStatusThePickupFlagThePartyAndTheNotes()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var notes = $"Shopify #3013\n{RawAddressPrefix} Cra 5, CALLI";
        var order = await CreateAsync(factory, Draft(setup, "#3013", notes: notes));

        var withoutParty = await FindStateAsync(factory, setup.TenantId, order.OrderId);
        await AttachAsync(factory, setup, order.OrderId, Party());
        var withParty = await FindStateAsync(factory, setup.TenantId, order.OrderId);
        await ExecuteOnOrderAsync(database, "UPDATE quotations.orders SET status = 'Archived', is_store_pickup = true WHERE id = @id", order.OrderId);
        var approvedPickup = await FindStateAsync(factory, setup.TenantId, order.OrderId);

        Assert.Equal(new ExternalShippingState(OrderStatus.Open, false, null, notes, IsEditable: true), withoutParty);
        Assert.Equal(new ExternalShippingState(OrderStatus.Open, false, Party(), "Shopify #3013", IsEditable: true), withParty);
        Assert.Equal(
            (OrderStatus.Archived, true, false),
            (approvedPickup?.Status, approvedPickup?.IsStorePickup, approvedPickup?.IsEditable));
        Assert.Null(await FindStateAsync(factory, Guid.CreateVersion7(), order.OrderId));
        Assert.Null(await FindStateAsync(factory, setup.TenantId, Guid.CreateVersion7()));
    }

    // Review Focus 3: un pedido que ya no está pendiente no recibe la parte, y nada cambia.
    [Fact]
    public async Task AttachShippingOnAnApprovedOrderIsNotPending()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3002", notes: $"{RawAddressPrefix} Cra 5"));
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var approve = new NpgsqlCommand(
                "UPDATE quotations.orders SET status = 'Archived' WHERE id = @id", connection);
            approve.Parameters.AddWithValue("id", order.OrderId);
            await approve.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var outcome = await writer.AttachShippingAsync(
            setup.TenantId, order.OrderId, Party(), RawAddressPrefix, [CityA], TestContext.Current.CancellationToken);

        Assert.Equal(ExternalShippingOutcomeKind.NotPending, outcome.Kind);
        Assert.Equal(OrderStatus.Archived, outcome.Status);
        Assert.Equal((null, null, $"{RawAddressPrefix} Cra 5"), await ReadShippingAsync(database, order.OrderId));
    }

    // Review Focus 4: si la parte se editó por fuera (hoy sólo por SQL, desvío S1), ya no es la que guardó Shopify.
    [Fact]
    public async Task CorrectShippingCityRespectsAPartyEditedBySql()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3003", parties: PartiesRequest(Party())));
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var update = new NpgsqlCommand(
                "UPDATE quotations.order_parties SET phone = '3009998877' WHERE order_id = @id AND role = 'Shipping'",
                connection);
            update.Parameters.AddWithValue("id", order.OrderId);
            await update.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        ExternalShippingOutcome edited;
        ExternalShippingOutcome untouched;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            edited = await writer.CorrectShippingCityAsync(
                setup.TenantId, order.OrderId, Party(), DepartmentId, CityB, [CityB], TestContext.Current.CancellationToken);
        }

        var second = await CreateAsync(factory, Draft(setup, "#3004", parties: PartiesRequest(Party())));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            untouched = await writer.CorrectShippingCityAsync(
                setup.TenantId, second.OrderId, Party(), DepartmentId, CityB, [CityB], TestContext.Current.CancellationToken);
        }

        Assert.Equal(ExternalShippingOutcomeKind.ShippingChanged, edited.Kind);
        Assert.Equal(("3009998877", (Guid?)CityA, (string?)null), await ReadShippingAsync(database, order.OrderId));
        Assert.Equal(ExternalShippingOutcomeKind.Applied, untouched.Kind);
        Assert.Equal(("3001112233", (Guid?)CityB, (string?)null), await ReadShippingAsync(database, second.OrderId));
    }

    // Cada rechazo del pedido vuelve como su resultado, no como excepción: el trabajo de Shopify lo cierra con su motivo en vez de
    // reintentarlo hasta Failed. Y en ninguno se toca el pedido.
    [Fact]
    public async Task AttachShippingOnAStorePickupOrderIsStorePickup()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3011", notes: $"{RawAddressPrefix} Cra 5"));
        await ExecuteOnOrderAsync(database, "UPDATE quotations.orders SET is_store_pickup = true WHERE id = @id", order.OrderId);

        var outcome = await AttachAsync(factory, setup, order.OrderId, Party());

        Assert.Equal((ExternalShippingOutcomeKind.StorePickup, (ExternalShippingParty?)null), (outcome.Kind, outcome.Party));
        Assert.Equal((null, null, $"{RawAddressPrefix} Cra 5"), await ReadShippingAsync(database, order.OrderId));
    }

    [Fact]
    public async Task AttachShippingOverAnotherPartyIsShippingPresent()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var other = Party() with { Phone = "3009998877" };
        var order = await CreateAsync(factory, Draft(setup, "#3012", parties: PartiesRequest(other)));

        var outcome = await AttachAsync(factory, setup, order.OrderId, Party());

        Assert.Equal((ExternalShippingOutcomeKind.ShippingPresent, other), (outcome.Kind, outcome.Party));
        Assert.Equal(("3009998877", (Guid?)CityA, (string?)null), await ReadShippingAsync(database, order.OrderId));
    }

    // Desvío S1: la misma parte en otra ciudad que el trabajo pidió la puso un intento anterior, con la ciudad que el sinónimo
    // tenía entonces. Es AlreadyApplied, y la parte vuelve como quedó guardada: el trabajo guarda esa ciudad en su huella, no la
    // que mandó.
    [Fact]
    public async Task AttachShippingRetriedWithAnotherCityReturnsThePartyAsPersisted()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3016", notes: $"{RawAddressPrefix} Cra 5"));
        await AttachAsync(factory, setup, order.OrderId, Party(CityB));

        var retried = await AttachAsync(factory, setup, order.OrderId, Party(), requested: [CityB, CityA]);

        Assert.Equal((ExternalShippingOutcomeKind.AlreadyApplied, Party(CityB)), (retried.Kind, retried.Party));
        Assert.Equal(("3001112233", (Guid?)CityB, (string?)null), await ReadShippingAsync(database, order.OrderId));
    }

    // La misma parte en una ciudad que el trabajo no pidió la puso una persona: gana ella, al poner la parte y al recorregirla.
    [Fact]
    public async Task OurPartyInACityNobodyRequestedIsLeftAsItIs()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3017", parties: PartiesRequest(Party(CityB))));

        var attached = await AttachAsync(factory, setup, order.OrderId, Party());
        ExternalShippingOutcome corrected;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
            corrected = await writer.CorrectShippingCityAsync(
                setup.TenantId, order.OrderId, Party(), DepartmentId, CityA, [CityA], TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            (ExternalShippingOutcomeKind.ShippingPresent, ExternalShippingOutcomeKind.ShippingChanged),
            (attached.Kind, corrected.Kind));
        Assert.Equal(("3001112233", (Guid?)CityB, (string?)null), await ReadShippingAsync(database, order.OrderId));
    }

    [Fact]
    public async Task AttachShippingWithAnIncompletePartyIsPartyIncomplete()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3013", notes: $"{RawAddressPrefix} Cra 5"));

        var outcome = await AttachAsync(factory, setup, order.OrderId, Party() with { Email = null });

        Assert.Equal(ExternalShippingOutcomeKind.PartyIncomplete, outcome.Kind);
        Assert.Equal((null, null, $"{RawAddressPrefix} Cra 5"), await ReadShippingAsync(database, order.OrderId));
    }

    // order.order.source_invalid: un pedido que no es de una plataforma no toma su parte de ella. Antes se propagaba como
    // excepción y el trabajo se reintentaba cinco veces para terminar Failed por algo que reintentar no arregla.
    [Fact]
    public async Task AttachShippingOnANonExternalOrderIsNotExternal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3014", notes: $"{RawAddressPrefix} Cra 5"));
        await ExecuteOnOrderAsync(database, "UPDATE quotations.orders SET source = 'Manual' WHERE id = @id", order.OrderId);

        var outcome = await AttachAsync(factory, setup, order.OrderId, Party());

        Assert.Equal(ExternalShippingOutcomeKind.NotExternal, outcome.Kind);
        Assert.Equal((null, null, $"{RawAddressPrefix} Cra 5"), await ReadShippingAsync(database, order.OrderId));
    }

    // Dos trabajos ponen la parte a la vez y los dos leen el pedido sin ella. El que pierde choca con IX_order_parties_order_role
    // (acá la otra parte entra por SQL sin subir la versión del pedido, para que choque sólo el índice): sale concurrency.conflict y
    // el trabajo reintenta, en vez de un 500 con el nombre del índice adentro.
    [Fact]
    public async Task AttachShippingLosingTheRaceForTheShippingPartyIsAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3015"));

        await using var scope = factory.Services.CreateAsyncScope();
        var racing = RacingOrderRepository.Wrap(
            scope.ServiceProvider.GetRequiredService<IOrderRepository>(),
            () => ExecuteOnOrderAsync(
                database,
                """
                INSERT INTO quotations.order_parties (id, order_id, role, name, phone, email, address, department_id, city_id)
                VALUES (gen_random_uuid(), @id, 'Shipping', 'Otra persona', '3005556677', 'otra@correo.co', 'Cll 1', NULL, NULL)
                """,
                order.OrderId));
        var service = ActivatorUtilities.CreateInstance<ExternalOrderService>(scope.ServiceProvider, racing);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => service.AttachShippingAsync(
            setup.TenantId, order.OrderId, Party(), RawAddressPrefix, [CityA], TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(("3005556677", (Guid?)null, (string?)null), await ReadShippingAsync(database, order.OrderId));
    }

    // Sin `requested`, la ciudad que se manda: el primer intento de un trabajo.
    private static async Task<ExternalShippingOutcome> AttachAsync(
        QepApiFactory factory, ExternalSetup setup, Guid orderId, ExternalShippingParty party, Guid[]? requested = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        return await writer.AttachShippingAsync(
            setup.TenantId, orderId, party, RawAddressPrefix, requested ?? [party.CityId!.Value],
            TestContext.Current.CancellationToken);
    }

    private static async Task<ExternalShippingState?> FindStateAsync(QepApiFactory factory, Guid tenantId, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>()
            .FindShippingStateAsync(tenantId, orderId, TestContext.Current.CancellationToken);
    }

    private static async Task ExecuteOnOrderAsync(PooledDatabase database, string sql, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", orderId);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Delega todo en el repositorio real; después de leer el pedido por id corre <c>afterFind</c>: otra escritura que
    /// llega entre la lectura y el guardado, sin depender del reloj.</summary>
    public class RacingOrderRepository : System.Reflection.DispatchProxy
    {
        private IOrderRepository inner = null!;
        private Func<Task> afterFind = null!;

        public static IOrderRepository Wrap(IOrderRepository inner, Func<Task> afterFind)
        {
            var proxy = Create<IOrderRepository, RacingOrderRepository>();
            var racing = (RacingOrderRepository)(object)proxy;
            racing.inner = inner;
            racing.afterFind = afterFind;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            var result = targetMethod.Invoke(inner, args);
            return targetMethod.Name == nameof(IOrderRepository.FindByIdAsync) ? ThenAsync((Task<Order?>)result!) : result;
        }

        private async Task<Order?> ThenAsync(Task<Order?> find)
        {
            var order = await find;
            await afterFind();
            return order;
        }
    }

    // Spec 2026-11-14 §4: aplicar una edición de Shopify compara la versión que se leyó al planear (412 si cambió).
    [Fact]
    public async Task ApplyEditWithAStaleVersionIsConcurrencyConflict()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3101", notes: "Shopify #3101"));
        var state = await FindEditStateAsync(factory, setup.TenantId, order.OrderId);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => ApplyEditAsync(
            factory,
            EditDraft(setup, order.OrderId, state!.Version - 1) with { ReplaceBuyerNotes = true, BuyerNotes = "Otra nota" }));

        Assert.Equal("concurrency.conflict", error.Code);
        var after = await FindEditStateAsync(factory, setup.TenantId, order.OrderId);
        Assert.Equal((state!.Version, (string?)null), (after!.Version, after.BuyerNotes));
    }

    [Fact]
    public async Task ApplyEditWritesOneHistoryEntryPerGroupWithoutAuthorAndAudits()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3102", notes: "Shopify #3102"));
        var state = await FindEditStateAsync(factory, setup.TenantId, order.OrderId);

        var applied = await ApplyEditAsync(
            factory,
            EditDraft(setup, order.OrderId, state!.Version) with
            {
                Lines = [new ExternalOrderLine(setup.ProductId, setup.ProductId, 1m, 11_900m, 0m, 19)],
                ReplaceBuyerNotes = true,
                BuyerNotes = "Dejar en portería",
            });

        Assert.Equal(state.Version + 1, applied.Version);
        Assert.Equal((1m, "Dejar en portería"), (Assert.Single(applied.Lines).Quantity, applied.BuyerNotes));
        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{order.OrderId}", TestContext.Current.CancellationToken);
        var edits = detail!.History.Where(entry => entry.EventType != "Created").ToArray();
        Assert.Equal(
            [("ItemsChanged", "Shopify editó los productos."), ("NotesChanged", "Shopify editó la nota del cliente.")],
            edits.Select(entry => (entry.EventType, entry.Details!)).OrderBy(entry => entry.EventType).ToArray());
        Assert.All(edits, entry => Assert.Null(entry.MemberId));
        var audit = Assert.Single(
            await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"),
            message => message.PayloadJson.Contains("quotation.order.external_edit_applied", StringComparison.Ordinal));
        using var auditPayload = JsonDocument.Parse(audit.PayloadJson);
        Assert.Equal("Integration", auditPayload.RootElement.GetProperty("actorType").GetString());
    }

    // Spec 2026-11-14 §5: la corrección del asesor en un pedido de Shopify deja historial con su membresía y auditoría con su sujeto.
    [Fact]
    public async Task CorrectByMemberWritesHistoryWithTheMemberAndAudits()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(factory, Draft(setup, "#3104", notes: "Shopify #3104", parties: PartiesRequest(Party())));
        var state = await FindEditStateAsync(factory, setup.TenantId, order.OrderId);
        var subjectId = Guid.CreateVersion7();

        ExternalOrderEditState corrected;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            corrected = await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().CorrectByMemberAsync(
                new ExternalOrderCorrection(
                    setup.TenantId, order.OrderId, state!.Version, Party(CityB), ReplaceBuyerNotes: true, "Dejar en portería",
                    setup.AdvisorId, subjectId, RawAddressPrefix, DateTimeOffset.UtcNow),
                TestContext.Current.CancellationToken);
        }

        Assert.Equal((CityB, "Dejar en portería"), (corrected.ShippingParty!.CityId!.Value, corrected.BuyerNotes));
        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{order.OrderId}", TestContext.Current.CancellationToken);
        var edits = detail!.History.Where(entry => entry.EventType != "Created").ToArray();
        Assert.Equal(
            [("NotesChanged", "Editó la nota del cliente."), ("PartiesChanged", "Editó la dirección de envío.")],
            edits.Select(entry => (entry.EventType, entry.Details!)).OrderBy(entry => entry.EventType).ToArray());
        Assert.All(edits, entry => Assert.Equal(setup.AdvisorId, entry.MemberId));
        var actions = (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(subjectId.ToString(), StringComparison.Ordinal))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["quotation.order.buyer_notes_changed", "quotation.order.shipping_party_changed"], actions);
    }

    [Fact]
    public async Task FindEditStateReturnsLinesShippingPartyAndBuyerNotes()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var order = await CreateAsync(
            factory,
            Draft(setup, "#3103", notes: "Shopify #3103", parties: PartiesRequest(Party())) with { BuyerNotes = "Sin cebolla" });

        var state = await FindEditStateAsync(factory, setup.TenantId, order.OrderId);

        Assert.NotNull(state);
        Assert.Equal((order.OrderId, OrderStatus.Open, true, false, false), (state.OrderId, state.Status, state.IsEditable, state.IsPrepared, state.IsInvoiced));
        Assert.Equal((OrderPaymentStatus.PaymentPending, setup.ClientId, "COP", false), (state.PaymentStatus, state.ClientId, state.Currency, state.IsStorePickup));
        // La tasa de la línea es la del producto (spec 2026-11-17 R1), y el IVA del pedido viaja aparte (R7).
        Assert.Equal(new ExternalOrderLineState(setup.ProductId, setup.ProductId, 2m, 11_900m, 0m, 19), Assert.Single(state.Lines));
        Assert.True(state.ChargesVat);
        Assert.Equal(ShippingDetails.None, state.Shipping);
        Assert.Equal(Party(), state.ShippingParty);
        Assert.Null(state.ShippingCountry);
        Assert.Equal(("Sin cebolla", "Shopify #3103"), (state.BuyerNotes, state.Notes));
        Assert.Null(await FindEditStateAsync(factory, Guid.CreateVersion7(), order.OrderId));
    }

    // Tarjeta 753: la integración no pasa por el recálculo, así que lo frena la unidad de trabajo, con el código del pedido
    // y no con el 22003 de Postgres.
    [Fact]
    public async Task AnExternalOrderThatDoesNotFitIsRejectedByTheOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        ExternalOrderLine[] tooLarge = [new(setup.ProductId, setup.ProductId, 99_999_999m, 100_000m, 0m, 19)];

        var onCreate = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => CreateAsync(factory, Draft(setup, "#9753") with { Lines = tooLarge }));

        Assert.Equal("order.order.total_too_large", onCreate.Code);
        Assert.Equal(0, await CountShopifyOrdersAsync(setup));
        var created = await CreateAsync(factory, Draft(setup, "#9754"));
        var before = await FindEditStateAsync(factory, setup.TenantId, created.OrderId);

        var onEdit = await Assert.ThrowsAsync<QuotationsDomainException>(() => ApplyEditAsync(
            factory, EditDraft(setup, created.OrderId, before!.Version) with { Lines = tooLarge }));

        Assert.Equal("order.order.total_too_large", onEdit.Code);
        var after = await FindEditStateAsync(factory, setup.TenantId, created.OrderId);
        Assert.Equal(before!.Version, after!.Version);
        Assert.Equal(before.Lines, after.Lines);
    }

    private static ExternalOrderEditDraft EditDraft(ExternalSetup setup, Guid orderId, long expectedVersion) =>
        new(setup.TenantId, orderId, expectedVersion, OrderSource.Shopify, null, null, null, false, null, RawAddressPrefix,
            DateTimeOffset.UtcNow);

    private static async Task<ExternalOrderEditState?> FindEditStateAsync(WebApplicationFactory<Program> factory, Guid tenantId, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>()
            .FindEditStateAsync(tenantId, orderId, TestContext.Current.CancellationToken);
    }

    private static async Task<ExternalOrderEditState> ApplyEditAsync(WebApplicationFactory<Program> factory, ExternalOrderEditDraft draft)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>()
            .ApplyEditAsync(draft, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateAsyncReturnsTheShippingPartyAsPersisted()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var padded = Party() with { Name = "  Ana Pérez  ", Phone = " 3001112233 " };

        var created = await CreateAsync(factory, Draft(setup, "#3005", parties: PartiesRequest(padded)));
        var keyed = await CreateAsync(factory, Draft(setup, "#3006", externalKey: "shop-1:order-3006", parties: PartiesRequest(padded)));
        var keyedAgain = await CreateAsync(factory, Draft(setup, "#3006", externalKey: "shop-1:order-3006"));
        var without = await CreateAsync(factory, Draft(setup, "#3007"));

        Assert.Equal(Party(), created.Shipping);
        Assert.Equal(Party(), keyed.Shipping);
        Assert.True(keyedAgain.AlreadyExisted);
        Assert.Equal(Party(), keyedAgain.Shipping);
        Assert.Null(without.Shipping);
    }

    // Spec costo de producto §4.3: un pedido que la plataforma entrega ya pagado congela todas sus líneas al crearse.
    [Fact]
    public async Task AnExternalOrderBornPaidFreezesItsLines()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        await OrderLineCostApiTests.SetCostAsync(connectionString, setup.ProductId, 6000m);

        var result = await CreateAsync(
            factory, Draft(setup, "#7001") with { PaymentStatus = OrderPaymentStatus.FullPaymentReceived });

        Assert.Equal(
            "6000.00|Manual",
            await OrderLineCostApiTests.LineCostAsync(connectionString, result.OrderId, setup.ProductId));
        Assert.NotNull(await OrderLineCostApiTests.PaidAtAsync(connectionString, result.OrderId));
    }

    // La rama Existing (D-S23) devuelve el pedido tal cual: ni consulta el catálogo ni toca las líneas.
    [Fact]
    public async Task ReingestingAPaidExternalOrderDoesNotLookUpCostsAgain()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var costs = new CountingOrderVariantCostLookup(setup.ProductId, 6000m);
        using var counted = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IOrderVariantCostLookup>();
            services.AddSingleton<IOrderVariantCostLookup>(costs);
        }));
        var draft = Draft(setup, "#7002", externalKey: "shop-1:7002") with
        {
            PaymentStatus = OrderPaymentStatus.FullPaymentReceived,
        };

        var first = await CreateAsync(counted, draft);
        var linesAfterFirst = await LinesAsync(connectionString, first.OrderId);
        var second = await CreateAsync(counted, draft);

        Assert.True(second.AlreadyExisted);
        Assert.Equal(first.OrderId, second.OrderId);
        Assert.Equal(1, costs.Calls);
        Assert.Equal(linesAfterFirst, await LinesAsync(connectionString, first.OrderId));
        Assert.Equal(
            "6000.00|Manual",
            await OrderLineCostApiTests.LineCostAsync(connectionString, first.OrderId, setup.ProductId));
    }

    // Revisión de la tarea 5: la plataforma también lleva a pagado. Se buscan las variantes que no congelaron.
    [Fact]
    public async Task SyncingAnExternalOrderToPaidFreezesItsLines()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var created = await CreateAsync(factory, Draft(setup, "#7003"));
        await OrderLineCostApiTests.SetCostAsync(connectionString, setup.ProductId, 6000m);
        Assert.Null(await OrderLineCostApiTests.PaidAtAsync(connectionString, created.OrderId));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().SyncPaymentStatusAsync(
                setup.TenantId, created.OrderId, OrderPaymentStatus.FullPaymentReceived,
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            "6000.00|Manual",
            await OrderLineCostApiTests.LineCostAsync(connectionString, created.OrderId, setup.ProductId));
        Assert.NotNull(await OrderLineCostApiTests.PaidAtAsync(connectionString, created.OrderId));
    }

    private static async Task<IReadOnlyList<string>> LinesAsync(string connectionString, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT id::text || '|' || coalesce(unit_cost::text, '') || '|' || coalesce(cost_captured_at::text, '') " +
            $"FROM quotations.order_items WHERE order_id = '{orderId}' ORDER BY id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>Cuenta las consultas de costo: lo que se prueba es que el reingreso no vuelva a consultar.</summary>
    private sealed class CountingOrderVariantCostLookup(Guid variantId, decimal cost) : IOrderVariantCostLookup
    {
        private int _calls;

        public int Calls => _calls;

        public Task<IReadOnlyDictionary<Guid, decimal>> FindAsync(
            Guid tenantId, string currency, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            IReadOnlyDictionary<Guid, decimal> found = variantIds.Contains(variantId)
                ? new Dictionary<Guid, decimal> { [variantId] = cost }
                : new Dictionary<Guid, decimal>();
            return Task.FromResult(found);
        }
    }

    private sealed record ExternalSetup(
        Guid TenantId, HttpClient Client, Guid ClientId, Guid ProductId, Guid AdvisorId,
        QuotationBillingAccountRequest Billing);

    private static async Task<ExternalSetup> ArrangeAsync(QepApiFactory factory, string[]? permissions = null)
    {
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, permissions ?? ManagerPermissions);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var advisorId = await OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        return new ExternalSetup(
            tenantId, client, clientId, productId, advisorId,
            new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency));
    }

    private static ExternalOrderDraft Draft(
        ExternalSetup setup,
        string reference,
        ShippingDetails? shipping = null,
        string? externalKey = null,
        string? externalShippingTitle = null,
        string? notes = null,
        QuotationPartiesRequest? parties = null,
        string? browserIp = null) =>
        new(
            setup.TenantId, OrderSource.Shopify, reference, setup.ClientId, setup.AdvisorId, null, notes, parties,
            setup.Billing, [new ExternalOrderLine(setup.ProductId, setup.ProductId, 2m, 11_900m, 0m, 19)],
            OrderPaymentStatus.PaymentPending, DateTimeOffset.UtcNow, shipping, externalKey, externalShippingTitle,
            BrowserIp: browserIp);

    // Spec 2026-12-05 §3.1: el borrador trae la IP tal como la leyó el parser y el dominio la guarda canónica.
    [Fact]
    public async Task CreateAsyncKeepsTheBrowserIpOfTheDraft()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;

        var result = await CreateAsync(factory, Draft(setup, "#9201", browserIp: " ::ffff:203.0.113.7 "));

        Assert.Equal("203.0.113.7", await BrowserIpAsync(factory, result.OrderId));
    }

    // Spec 2026-12-05 §3.1: un alta repetida con la misma clave no escribe nada, tampoco la IP (sin relleno).
    [Fact]
    public async Task CreateAsyncWithSameExternalKeyKeepsTheBrowserIpOfTheExisting()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;

        var first = await CreateAsync(factory, Draft(setup, "#9202", externalKey: "shop-1:order-9202"));
        var second = await CreateAsync(
            factory, Draft(setup, "#9202", externalKey: "shop-1:order-9202", browserIp: "203.0.113.9"));

        Assert.True(second.AlreadyExisted);
        Assert.Null(await BrowserIpAsync(factory, first.OrderId));
    }

    // Spec 2026-12-05 §6 (CA-13): customers/redact borra la IP de los pedidos con esas claves, y sólo de ésos: otra clave del
    // mismo tenant, la misma clave en otro origen y la misma clave en otro tenant quedan intactas. No sube la versión ni la fecha
    // de actualización (no es una edición del pedido), y repetirlo no encuentra nada.
    [Fact]
    public async Task RedactBrowserIpClearsOnlyTheGivenKeysOfThatTenantAndSource()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var other = await ArrangeAsync(factory);
        using var __ = other.Client;
        const string Key = "shop-1:order-9301";
        var named = await CreateAsync(factory, Draft(setup, "#9301", externalKey: Key, browserIp: "203.0.113.7"));
        var notNamed = await CreateAsync(factory, Draft(setup, "#9302", externalKey: "shop-1:order-9302", browserIp: "203.0.113.8"));
        var otherSource = await CreateAsync(factory, Draft(setup, "#9303", externalKey: "shop-1:order-9303", browserIp: "203.0.113.9"));
        await MoveToAnotherSourceAsync(factory, otherSource.OrderId, OrderSource.Wholesale, Key);
        var otherTenant = await CreateAsync(factory, Draft(other, "#9301", externalKey: Key, browserIp: "203.0.113.10"));
        var before = await VersionAndUpdatedAtAsync(factory, named.OrderId);

        var cleared = await RedactAsync(factory, setup.TenantId, [Key, "shop-1:order-sin-pedido"]);
        var again = await RedactAsync(factory, setup.TenantId, [Key]);

        Assert.Equal((1, 0), (cleared, again));
        Assert.Null(await BrowserIpAsync(factory, named.OrderId));
        Assert.Equal(before, await VersionAndUpdatedAtAsync(factory, named.OrderId));
        Assert.Equal("203.0.113.8", await BrowserIpAsync(factory, notNamed.OrderId));
        Assert.Equal("203.0.113.9", await BrowserIpAsync(factory, otherSource.OrderId));
        Assert.Equal("203.0.113.10", await BrowserIpAsync(factory, otherTenant.OrderId));
    }

    private static async Task<int> RedactAsync(QepApiFactory factory, Guid tenantId, IReadOnlyCollection<string> keys)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>().RedactBrowserIpAsync(
            tenantId, OrderSource.Shopify, keys, TestContext.Current.CancellationToken);
    }

    /// <summary>Hoy sólo Shopify entra por el puerto externo: el pedido de «otro origen» con la misma clave se arma moviéndolo por
    /// SQL.</summary>
    private static async Task MoveToAnotherSourceAsync(QepApiFactory factory, Guid orderId, OrderSource source, string externalKey)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = new OrderId(orderId);
        await scope.ServiceProvider.GetRequiredService<Modules.Quotations.Infrastructure.Persistence.QuotationsDbContext>().Orders
            .Where(order => order.Id == id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(order => order.Source, source)
                    .SetProperty(order => order.ExternalKey, externalKey),
                TestContext.Current.CancellationToken);
    }

    private static async Task<(long Version, DateTimeOffset UpdatedAt)> VersionAndUpdatedAtAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = new OrderId(orderId);
        var row = await scope.ServiceProvider.GetRequiredService<Modules.Quotations.Infrastructure.Persistence.QuotationsDbContext>().Orders
            .AsNoTracking()
            .Where(order => order.Id == id)
            .Select(order => new { order.Version, order.UpdatedAt })
            .SingleAsync(TestContext.Current.CancellationToken);
        return (row.Version, row.UpdatedAt);
    }

    private static async Task<string?> BrowserIpAsync(QepApiFactory factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<Modules.Quotations.Infrastructure.Persistence.QuotationsDbContext>();
        var id = new OrderId(orderId);
        return await dbContext.Orders
            .Where(order => order.Id == id)
            .Select(order => order.BrowserIp)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    // Review Focus 3 (baseline D22): el webhook de Shopify nunca falla por la resolución municipal. La empresa tiene su
    // ReteICA en otro municipio y la de su municipio inactiva; el cliente es agente en el municipio de la empresa.
    [Fact]
    public async Task ExternalOrderNeverFailsOnMunicipalResolution()
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;
        var (city, other) = await EnsureCityIdsInTwoDepartmentsAsync(setup.Client);
        var elsewhere = await InsertWithholdingRateAsync(factory, setup.TenantId, "ReteICA otra", "ReteICA", 1m, cityId: other.CityId);
        var inactive = await InsertWithholdingRateAsync(factory, setup.TenantId, "ReteICA vieja", "ReteICA", 0.5m, cityId: city.CityId);
        await ChangeTaxRateAsync(factory, inactive, isActive: false);
        await AssignCompanyWithholdingRateAsync(factory, setup.TenantId, setup.Billing.CompanyId, elsewhere);
        await AssignCompanyWithholdingRateAsync(factory, setup.TenantId, setup.Billing.CompanyId, inactive);
        await SetWithholdingAgentAsync(factory, setup.TenantId, setup.ClientId, city.CityId);

        var result = await CreateAsync(factory, Draft(setup, "#9101"));

        var detail = await setup.Client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(setup.TenantId)}/{result.OrderId}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Empty(detail.Order.Withholdings);
        Assert.Equal(city.CityId, detail.OperationCity?.Id);
        Assert.Equal("NoCompanyRate", Assert.Single(detail.MunicipalWithholdings).Status);
    }

    // Las fuentes que no son de una plataforma no entran por el puerto externo: la tienda se toma desde QEP (Store).
    [Theory]
    [InlineData(OrderSource.Quotation)]
    [InlineData(OrderSource.Manual)]
    [InlineData(OrderSource.Store)]
    public async Task CreateRejectsASourceThatIsNotAnExternalPlatform(OrderSource source)
    {
        var factory = await sharedHost.StartTestAsync();
        var setup = await ArrangeAsync(factory);
        using var _ = setup.Client;

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            CreateAsync(factory, Draft(setup, "#9001") with { Source = source }));

        Assert.Equal(ExternalOrderErrors.SourceInvalid, error.Code);
    }

    // Un scope por llamada, como el worker: cada una con su DbContext.
    private static async Task<ExternalOrderResult> CreateAsync(WebApplicationFactory<Program> factory, ExternalOrderDraft draft)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        return await writer.CreateAsync(draft, TestContext.Current.CancellationToken);
    }

    private static async Task<int> CountShopifyOrdersAsync(ExternalSetup setup)
    {
        var page = await setup.Client.GetFromJsonAsync<OrdersPageResponse>(
            $"{OrdersUrl(setup.TenantId)}?source=Shopify", TestContext.Current.CancellationToken);
        return page!.Total;
    }

    // La membresía activa del owner, por el puerto de Tenancy: el roster HTTP exige un permiso que
    // ManagerPermissions no concede, y lo que se prueba acá no es ese endpoint.
    internal static async Task<Guid> OwnerMembershipIdAsync(QepApiFactory factory, Guid tenantId, Guid ownerUserId)
    {
        using var scope = factory.Services.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IMembershipDirectory>();
        var membershipId = await directory.FindActiveMembershipIdAsync(ownerUserId, tenantId, TestContext.Current.CancellationToken);
        Assert.NotNull(membershipId);
        return membershipId.Value;
    }
}
