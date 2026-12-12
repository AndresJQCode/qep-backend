using System.Net;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Pdf;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary><c>GET /{id}/pdf</c> con el renderer falso del harness: nunca sale a <c>qcode-pdf</c>.</summary>
public sealed class PurchaseOrderPdfApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string PdfUrl(Guid tenantId, Guid orderId) => $"{OrderUrl(tenantId, orderId)}/pdf";

    [Fact]
    public async Task PdfReturnsApplicationPdfWithTheNumberAsFileName()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));
        using var reader = CreateReader(Factory, scenario.Tenant);

        var response = await reader.GetAsync(PdfUrl(scenario.TenantId, order.Id), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("OC-0001.pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(Ct)));
        var document = Factory.Services.GetRequiredService<FakePurchaseOrderPdfRenderer>().LastDocument!;
        Assert.Equal(
            ("Purchases API Tests", "OC-0001", "Borrador", "Textiles Andinos", "$ 238"),
            (document.TenantName, document.Number, document.StatusLabel, document.SupplierName, document.Total));
        // El proveedor de PurchasesApiHarness es TAX_ID (68a3cf7e6).
        Assert.StartsWith("Identificación tributaria ", document.SupplierIdentification);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Cancelled")]
    public async Task PdfIsAvailableInEveryStatus(string status)
    {
        using var scenario = await NewScenarioAsync(Factory);
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));
        if (status == "Cancelled")
        {
            order = await TransitionAsync(scenario.Manager, scenario.TenantId, order, "cancel");
        }

        var response = await scenario.Manager.GetAsync(PdfUrl(scenario.TenantId, order.Id), Ct);

        Assert.Equal(status, order.Status);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task PdfOfAnotherTenantsRouteIs403()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));
        using var outsider = CreateManager(Factory, await NewTenantAsync(Factory));

        var response = await outsider.GetAsync(PdfUrl(scenario.TenantId, order.Id), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }

    // Spec 2026-12-11, criterio 4: Compras ya respondía 502 y sigue igual; esta prueba (verde antes y después del cambio del
    // bloque C) amarra que el contrato no se movió al pasar por el cliente compartido. Adaptador y cliente reales; sólo el borde de
    // `qcode-pdf` es falso, y devuelve 200 sin bytes (antes de esta tarjeta tampoco se aceptaba un PDF vacío en Compras).
    [Fact]
    public async Task AnEmptyPdfFromQCodePdfIs502RenderFailed()
    {
        // Host propio: la prueba deriva el host para sustituir el adaptador y el borde HTTP de `qcode-pdf`.
        await using var database = await StartDatabaseAsync();
        using var seeding = new QepApiFactory(database.GetConnectionString());
        var handler = QCodePdfStubHandler.Responding(HttpStatusCode.OK, []);
        using var real = seeding.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPurchaseOrderPdfRenderer>();
            services.AddSingleton<IPurchaseOrderPdfRenderer, PurchaseOrderPdfRenderer>();
            services.AddHttpClient(QCodePdfClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        }));
        using var scenario = await NewScenarioAsync(seeding);
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));
        using var reader = real.CreateClient();
        reader.DefaultRequestHeaders.Add("X-Subject-Id", scenario.Tenant.SubjectId.ToString());
        reader.DefaultRequestHeaders.Add("X-Tenant-Id", scenario.TenantId.ToString());
        reader.DefaultRequestHeaders.Add("X-Permissions", PurchasesPermissions.OrderRead);
        using var request = new HttpRequestMessage(HttpMethod.Get, PdfUrl(scenario.TenantId, order.Id));

        using var response = await reader.SendAsync(request, Ct);

        await ApiEvidence.WriteAsync("Compras_pdf_qcode_vacio_502.json", request, null, response);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var problem = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("purchases.order.pdf_render_failed", problem.GetProperty("code").GetString());
        Assert.Equal("qcode-pdf returned an empty document.", problem.GetProperty("detail").GetString());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task PdfOfAnUnknownOrderIs404()
    {
        using var scenario = await NewScenarioAsync(Factory);

        var response = await scenario.Manager.GetAsync(PdfUrl(scenario.TenantId, Guid.CreateVersion7()), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("purchases.order.not_found", await CodeOfAsync(response));
    }
}
