using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Invoicing.Application;
using Modules.Siigo.IntegrationTests;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Spec 2026-12-16 (CA-1 y CA-2): fallas de Siigo (por el doble de su red) y del proveedor ficticio en una misma lista, por HTTP contra la
/// base real, y ninguna credencial guardada ni devuelta. Para el ficticio el enmascarado lo hace el propio doble: su prueba fija el camino
/// común (puerto, tabla y API); lo que enmascara un proveedor real lo fija la parte de Siigo.
/// </summary>
public sealed class MultiProviderCallFailuresApiTests
{
    private const string AccessKey = "siigo-access-key-sentinel";
    private const string SiigoRejection = """{"Errors":[{"Code":"invalid_customer","Message":"Cliente invalido"}]}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // CA-1.
    [Fact]
    public async Task ASiigoFailureAndAFakeFailureComeTogetherAndTheFilterSeparatesThem()
    {
        await using var setup = await Setup.CreateAsync();
        setup.SiigoApi.On("/v1/invoices", HttpStatusCode.BadRequest, SiigoRejection);
        setup.Provider.Answer = _ => new InvoiceSendResult.Rejected(InvoiceRejection.Data, "invalid_field", null, null);

        await setup.IssueAsync(setup.Cafe, setup.North);
        var all = await setup.OkAsync(HttpMethod.Get, setup.Failures(), evidence: "invoicing_call_failures_two_providers.json");
        var siigo = await setup.OkAsync(
            HttpMethod.Get, setup.Failures("?provider=siigo"), evidence: "invoicing_call_failures_two_providers_siigo.json");
        var fake = await setup.OkAsync(HttpMethod.Get, setup.Failures("?provider=fake"));

        Assert.Equal(2, all.GetProperty("total").GetInt32());
        var cafeKey = await setup.IdempotencyKeyAsync(setup.Cafe);
        var northKey = await setup.IdempotencyKeyAsync(setup.North);
        var expectedSiigo = ("siigo", "Siigo", "InvoiceCreate", cafeKey);
        var expectedFake = ("fake", "Proveedor de pruebas", "Send", northKey);
        Assert.Equal([expectedFake, expectedSiigo], Rows(all).OrderBy(row => row.Key, StringComparer.Ordinal));
        Assert.Equal([expectedSiigo], Rows(siigo));
        Assert.Equal(1, siigo.GetProperty("total").GetInt32());
        Assert.Equal([expectedFake], Rows(fake));
        Assert.Equal(1, fake.GetProperty("total").GetInt32());
    }

    // CA-2.
    [Fact]
    public async Task NoProviderCredentialIsStoredOrReturned()
    {
        await using var setup = await Setup.CreateAsync();
        // Un 500, no un 401: la clave no queda marcada como rechazada y el segundo intento vuelve a autenticar.
        setup.SiigoApi.OnSequence("/auth", (HttpStatusCode.InternalServerError, """{"Errors":[{"Code":"auth_unavailable"}]}"""));
        setup.SiigoApi.On("/v1/invoices", HttpStatusCode.BadRequest, SiigoRejection);
        setup.Provider.Answer = _ => new InvoiceSendResult.Rejected(InvoiceRejection.Data, "invalid_field", null, null);

        await setup.IssueAsync(setup.Cafe);
        await setup.IssueAsync(setup.Cafe, setup.North);

        // Cada máscara que declara cada Proveedor de facturación registrado está puesta en alguna fila suya.
        await using (var scope = setup.World.Factory.Services.CreateAsyncScope())
        {
            var providers = scope.ServiceProvider.GetServices<IInvoicingProvider>().ToList();
            Assert.Equal(["fake", "siigo"], providers.Select(provider => provider.Key).Order(StringComparer.Ordinal));
            foreach (var provider in providers)
            {
                Assert.NotEmpty(provider.CallFailures.Masks);
                foreach (var mask in provider.CallFailures.Masks)
                {
                    var masked = await InvoicingApiHarness.ScalarAsync<long>(
                        setup.World.ConnectionString,
                        "SELECT count(*) FROM invoicing.call_failures WHERE provider_key = @key AND strpos(request_curl, @mask) > 0",
                        ("key", provider.Key),
                        ("mask", mask.Placeholder));
                    Assert.True(masked > 0, $"{provider.Key} has no row masking {mask.Credential}.");
                }
            }
        }

        string[] secrets = [AccessKey, FakeSiigoApi.Token, FakeInvoicingProvider.KeySentinel];
        var stored = await InvoicingApiHarness.ScalarAsync<string>(
            setup.World.ConnectionString, "SELECT string_agg(f::text, E'\\n') FROM invoicing.call_failures f");
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, stored, StringComparison.Ordinal));

        var list = await setup.OkAsync(HttpMethod.Get, setup.Failures());
        var auth = Assert.Single(
            list.GetProperty("items").EnumerateArray(), item => item.GetProperty("operation").GetString() == "Auth");
        foreach (var item in list.GetProperty("items").EnumerateArray())
        {
            var id = item.GetProperty("id").GetGuid();
            var detail = await setup.OkAsync(
                HttpMethod.Get,
                setup.Failures($"/{id}"),
                evidence: id == auth.GetProperty("id").GetGuid() ? "invoicing_call_failure_masked_detail.json" : null);
            Assert.All(secrets, secret => Assert.DoesNotContain(secret, detail.GetRawText(), StringComparison.Ordinal));
        }

        // Control positivo: las credenciales sí salieron hacia cada proveedor.
        Assert.Contains(setup.SiigoApi.Calls, call => call.Header("Authorization") == $"Bearer {FakeSiigoApi.Token}");
        Assert.Contains(setup.SiigoApi.Calls, call => call.Path == "/auth" && call.Body!.Contains(AccessKey, StringComparison.Ordinal));
        Assert.Contains(FakeInvoicingProvider.KeySentinel, setup.Provider.SentKeys);
    }

    private static IEnumerable<(string Key, string Name, string Operation, string IdempotencyKey)> Rows(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(item => (
            item.GetProperty("provider").GetProperty("key").GetString()!,
            item.GetProperty("provider").GetProperty("name").GetString()!,
            item.GetProperty("operation").GetString()!,
            item.GetProperty("idempotencyKey").GetString()!));

    /// <summary>El café factura con «Siigo principal» y la distribuidora con el proveedor ficticio; un pedido pagado de cada una, el reloj de
    /// la prueba y un cliente que factura y lee las fallas.</summary>
    private sealed record Setup(
        InvoicingWorld World,
        FakeSiigoApi SiigoApi,
        FakeInvoicingProvider Provider,
        PaidOrder Cafe,
        PaidOrder North,
        ShiftedTime Time,
        HttpClient Client) : InvoicingHttpSetup(World, Client, Time, null)
    {
        public string Failures(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/call-failures{tail}";

        public static async Task<Setup> CreateAsync()
        {
            var siigo = new FakeSiigoApi();
            var fake = new FakeInvoicingProvider();
            var time = new ShiftedTime();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
            {
                services.AddScoped<IInvoicingProvider>(provider =>
                    new ScopedFakeInvoicingProvider(fake, provider.GetRequiredService<IInvoicingCallFailureLog>()));
                services.Replace(ServiceDescriptor.Singleton<IClock>(time));
                InvoicingWorld.UseSimulatedSiigo(services, siigo);
            });
            // El host registra el doble envuelto en ScopedFakeInvoicingProvider, así que el mundo no lo encuentra para enlazarlo.
            await InvoicingApiHarness.LinkFakeProviderConnectionAsync(world.Factory, world.TenantId, fake);
            await world.AssignAsync(world.NorthCompany, fake.ConnectionId, expectedVersion: 0);
            var cafe = await world.PrepareSiigoIssueAsync(siigo);
            var north = await world.SeedPaidOrderAsync(world.NorthCompany, cafe);
            return new Setup(
                world, siigo, fake, cafe, north, time,
                world.ClientWith(InvoicingPermissions.InvoiceIssue, InvoicingPermissions.CallsRead));
        }

        /// <summary>Una tanda de esos pedidos y una pasada del worker con el reloj de la prueba.</summary>
        public async Task IssueAsync(params PaidOrder[] orders)
        {
            var created = await SendAsync(
                HttpMethod.Post, Batches(), new { orderIds = orders.Select(order => order.OrderId).ToArray() });
            Assert.True(created.Status == HttpStatusCode.Accepted, $"{(int)created.Status}: {created.Body}");
            await DrainAsync();
        }

        public Task<string> IdempotencyKeyAsync(PaidOrder order) =>
            InvoicingApiHarness.ScalarAsync<string>(
                World.ConnectionString,
                "SELECT idempotency_key FROM invoicing.invoices WHERE order_id = @order AND kind = 'Order'",
                ("order", order.OrderId));
    }
}
