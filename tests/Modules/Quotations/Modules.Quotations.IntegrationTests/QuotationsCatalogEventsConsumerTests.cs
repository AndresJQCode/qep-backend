using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using ProductDto = Modules.Quotations.IntegrationTests.QuotationsApiHarness.ProductDto;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 903: los borradores siguen el precio y el impuesto del catálogo. El catálogo se edita por la API (que deja
/// <c>catalog.pricing.changed.v1</c> en el outbox) y los dos procesadores se vacían a mano: el host de prueba no corre workers.
///
/// Fixture: empresa colombiana, un producto «Vela» de 119.000 con IVA del 19 % adentro (base 100.000) y sin descuentos por
/// escala.
/// </summary>
public sealed class QuotationsCatalogEventsConsumerTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string ChangedEvent = "catalog.pricing.changed.v1";
    private const string Consumer = "quotations.catalog-events";
    private const string Code = "VEL-903";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // CA-1 y CA-7.
    [Fact]
    public async Task ChangingThePriceUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);
        Assert.Equal((119_000m, 119_000m), (Assert.Single(created.Items).UnitPrice, created.Total));

        await PutProductAsync(fx, 238_000m);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((238_000m, 238_000m, 38_000m), (Assert.Single(saved.Items).UnitPrice, saved.Total, saved.TaxAmount));
        Assert.Equal(created.Version + 1, saved.Version);
        var entry = Assert.Single(await SystemEditsAsync(fx, created.Id));
        Assert.Contains("el total pasó de 119.000 a 238.000", entry.Details, StringComparison.Ordinal);
        Assert.Contains("precio 119.000 → 238.000", entry.Details, StringComparison.Ordinal);
        Assert.Single(await AuditActionsAsync(fx, created.Id), action => action == CatalogPricingApplier.AuditAction);
        await AssertNothingPendingAsync(fx);
    }

    // CA-2: se le asigna otra tasa al producto.
    [Fact]
    public async Task ChangingTheProductTaxUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);
        Assert.Equal((19, 19_000m), (Assert.Single(created.Items).TaxPercentage, created.TaxAmount));
        var reduced = await CreateTaxRateAsync(fx.Client, fx.TenantId, "IVA 5%", 5);

        await PutProductAsync(fx, 119_000m, taxRateId: reduced);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((5, 5_666.67m), (Assert.Single(saved.Items).TaxPercentage, saved.TaxAmount));
        Assert.Contains("IVA 19 % → 5 %", Assert.Single(await SystemEditsAsync(fx, created.Id)).Details, StringComparison.Ordinal);
    }

    // CA-2: cambia el porcentaje de la tasa que el producto ya tiene.
    [Fact]
    public async Task ChangingTheRatePercentageUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);

        using var response = await fx.Client.PutAsJsonAsync(
            $"{CatalogUrl(fx)}/tax-rates/{fx.Vat}", new { name = "IVA 19%", percentage = 5 }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((5, 5_666.67m), (Assert.Single(saved.Items).TaxPercentage, saved.TaxAmount));
        Assert.Equal(created.Version + 1, saved.Version);
    }

    // CA-3: la lista del canal, su porcentaje y el precio propio de la variante.
    [Fact]
    public async Task ChangingTheListTheOverrideOrTheChannelUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{CatalogUrl(fx)}/price-lists", new { name = "Asesores", adjustmentPercent = -10m, visibility = "AllActive" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<PriceListDetailDto>(Ct))!;

        using var assigned = await fx.Client.PutAsJsonAsync(
            $"{CatalogUrl(fx)}/channel-prices",
            new { channels = new[] { new { channel = "Quotations", priceListId = (Guid?)list.Id } } },
            Ct);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await DrainAsync(fx.Factory);
        Assert.Equal(107_100m, (await GetAsync(fx, created.Id)).Total);

        var listUrl = $"{CatalogUrl(fx)}/price-lists/{list.Id}";
        using var updated = await SendAsync(
            fx.Client, HttpMethod.Put, listUrl, new { name = "Asesores", adjustmentPercent = -20m, visibility = "AllActive" },
            ifMatch: list.Version.ToString(CultureInfo.InvariantCulture));
        Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync(Ct));
        await DrainAsync(fx.Factory);
        Assert.Equal(95_200m, (await GetAsync(fx, created.Id)).Total);

        var version = (await updated.Content.ReadFromJsonAsync<PriceListDetailDto>(Ct))!.Version;
        using var overrides = await SendAsync(
            fx.Client, HttpMethod.Put, $"{listUrl}/overrides",
            new { set = new[] { new { variantId = fx.ProductId, currency = "COP", amount = 90_000m } } },
            ifMatch: version.ToString(CultureInfo.InvariantCulture));
        Assert.True(overrides.IsSuccessStatusCode, await overrides.Content.ReadAsStringAsync(Ct));
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((90_000m, 90_000m), (Assert.Single(saved.Items).UnitPrice, saved.Total));
        Assert.Equal(created.Version + 3, saved.Version);
    }

    // CA-4. Diez unidades: por debajo de la compra mínima de la empresa ningún descuento por escala se aplica.
    [Fact]
    public async Task ChangingAScaleUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx, quantity: 10m);
        Assert.Equal((0m, 1_190_000m), (Assert.Single(created.Items).DiscountPercentage, created.Total));

        await PutProductAsync(fx, 119_000m, scales:
            [new { fromUnit = 1, toUnit = 999_999, discount = 10m, restriction = "multiple", multiple = 1 }]);
        await DrainAsync(fx.Factory);


        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((10m, 1_071_000m), (Assert.Single(saved.Items).DiscountPercentage, saved.Total));
        Assert.Contains("descuento 0 % → 10 %", Assert.Single(await SystemEditsAsync(fx, created.Id)).Details, StringComparison.Ordinal);
    }

    // CA-5: la importación por Excel.
    [Fact]
    public async Task AnImportUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);

        using var form = Upload(["Código", "Producto", "Precio base COP"], [Code, "Vela", "238000"]);
        using var response = await fx.Client.PostAsync($"{CatalogUrl(fx)}/products/import", form, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((238_000m, created.Version + 1), (saved.Total, saved.Version));
    }

    // CA-5: el camino de Shopify y Compras.
    [Fact]
    public async Task AnExternalUpdateUpdatesTheStoredDraft()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var external = await WriteAsync(fx, writer => writer.CreateAsync(External(fx, 119_000m), Ct));
        var created = await DraftAsync(fx, variantId: external.VariantIdsByKey["1"]);
        Assert.Equal(119_000m, created.Total);

        await WriteAsync(
            fx, writer => writer.UpdateAsync(external.ProductId, External(fx, 238_000m), external.VariantIdsByKey, Ct));
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((238_000m, created.Version + 1), (saved.Total, saved.Version));
    }

    // CA-6.
    [Fact]
    public async Task DeactivatingKeepsThePriceAndReactivatingFollowsAgain()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);
        // Se desactiva antes de actualizar el borrador: el PUT no edita un producto inactivo.
        await PutProductAsync(fx, 238_000m);
        await ToggleAsync(fx, "deactivate");
        await DrainAsync(fx.Factory);

        var kept = await GetAsync(fx, created.Id);
        Assert.Equal((119_000m, 119_000m, created.Version), (Assert.Single(kept.Items).UnitPrice, kept.Total, kept.Version));
        Assert.Empty(await SystemEditsAsync(fx, created.Id));

        await ToggleAsync(fx, "activate");
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((238_000m, created.Version + 1), (saved.Total, saved.Version));
    }

    // CA-8.
    [Fact]
    public async Task SavingTheProductUnchangedKeepsTheVersion()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);

        await PutProductAsync(fx, 119_000m);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((created.Version, created.UpdatedAt), (saved.Version, saved.UpdatedAt));
        Assert.Empty(await SystemEditsAsync(fx, created.Id));
        await AssertNothingPendingAsync(fx);
    }

    // CA-9: sólo el borrador se mueve.
    [Fact]
    public async Task SentAndConvertedQuotationsAndOrdersAreUntouched()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var sent = await CreateSentQuotationAsync(fx.Client, fx.Factory, fx.TenantId, fx.CustomerId, fx.ProductId);
        var converted = await CreateSentQuotationAsync(fx.Client, fx.Factory, fx.TenantId, fx.CustomerId, fx.ProductId);
        using var conversion = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{converted.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        Assert.True(conversion.StatusCode == HttpStatusCode.Created, await conversion.Content.ReadAsStringAsync(Ct));
        var control = await DraftAsync(fx);
        var sentBefore = await GetAsync(fx, sent.Id);
        var convertedBefore = await GetAsync(fx, converted.Id);
        var orderBefore = await OrderAsync(fx, converted.Id);

        await PutProductAsync(fx, 238_000m);
        await DrainAsync(fx.Factory);

        var sentAfter = await GetAsync(fx, sent.Id);
        var convertedAfter = await GetAsync(fx, converted.Id);
        Assert.Equal((sentBefore.Version, sentBefore.Total), (sentAfter.Version, sentAfter.Total));
        Assert.Equal((convertedBefore.Version, convertedBefore.Total), (convertedAfter.Version, convertedAfter.Total));
        Assert.Equal(orderBefore, await OrderAsync(fx, converted.Id));
        Assert.Equal(238_000m, (await GetAsync(fx, control.Id)).Total);
        await AssertNothingPendingAsync(fx);
    }

    [Fact]
    public async Task ManyChangesInARowUpdateTheDraftOnce()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);

        await PutProductAsync(fx, 130_900m);
        await PutProductAsync(fx, 142_800m);
        await PutProductAsync(fx, 154_700m);
        await DrainAsync(fx.Factory);

        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((154_700m, created.Version + 1), (saved.Total, saved.Version));
        var entry = Assert.Single(await SystemEditsAsync(fx, created.Id));
        Assert.Contains("el total pasó de 119.000 a 154.700", entry.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAdvisorWithTheOldVersionGets412()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var open = await DraftAsync(fx);
        await PutProductAsync(fx, 238_000m);
        await DrainAsync(fx.Factory);

        using var response = await SendAsync(
            fx.Client, HttpMethod.Put, $"{QuotationsUrl(fx.TenantId)}/{open.Id}",
            new SaveQuotationRequest(
                open.ValidUntil, open.PaymentMethod, "Escrito con el borrador abierto", null, null,
                [new QuotationEditItemRequest(fx.ProductId, 1m)]),
            ifMatch: open.Version.ToString(CultureInfo.InvariantCulture));

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.PreconditionFailed, $"{(int)response.StatusCode} {text}");
        Assert.Contains("concurrency.conflict", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePdfIsRenderedAgainAfterTheChange()
    {
        var fx = await SetUpAsync(await sharedHost.StartTestAsync());
        var created = await DraftAsync(fx);
        await ExportPdfAsync(fx, created.Id);
        fx.Factory.PdfRenderer.Reset();
        await ExportPdfAsync(fx, created.Id);
        Assert.Null(fx.Factory.PdfRenderer.LastDocument);

        await PutProductAsync(fx, 238_000m);
        await DrainAsync(fx.Factory);
        await ExportPdfAsync(fx, created.Id);

        Assert.Equal(238_000m, fx.Factory.PdfRenderer.LastDocument?.Total);
    }

    // Spec 903 §3.8: el borrador que ya estaba viejo (su evento nunca salió) lo arregla el script de ops. Préstamo propio: el
    // script lee toda la base.
    [Fact]
    public async Task TheBackfillScriptRefreshesAStaleDraft()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var created = await DraftAsync(fx);
        await PutProductAsync(fx, 238_000m);
        Assert.Equal(1, await ExecuteSqlAsync(
            fx.Factory,
            $"DELETE FROM platform.outbox_messages WHERE event_name = '{ChangedEvent}' AND payload ->> 'tenantId' = '{fx.TenantId}'"));
        await DrainAsync(fx.Factory);
        Assert.Equal(119_000m, (await GetAsync(fx, created.Id)).Total);
        var script = await File.ReadAllTextAsync(BackfillScriptPath(), Ct);
        Assert.EndsWith("ROLLBACK;", script.TrimEnd(), StringComparison.Ordinal);

        // Tal como está en el repo no deja nada.
        await RunScriptAsync(lease.Database.GetConnectionString(), script);
        Assert.Equal(0, await PendingAsync(fx));

        var committing = $"{script.TrimEnd()[..^"ROLLBACK;".Length]}COMMIT;";
        await RunScriptAsync(lease.Database.GetConnectionString(), committing);
        Assert.Equal(1, await PendingAsync(fx));
        await DrainAsync(fx.Factory);
        var saved = await GetAsync(fx, created.Id);
        Assert.Equal((238_000m, created.Version + 1), (saved.Total, saved.Version));

        // Una segunda corrida no cambia nada.
        await RunScriptAsync(lease.Database.GetConnectionString(), committing);
        await DrainAsync(fx.Factory);
        Assert.Equal(saved.Version, (await GetAsync(fx, created.Id)).Version);
        await AssertNothingPendingAsync(fx);
    }

    private static async Task RunScriptAsync(string connectionString, string script)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static string BackfillScriptPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "ops", "2026-12-28-refresh-draft-catalog-prices.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"ops/2026-12-28-refresh-draft-catalog-prices.sql not found above {AppContext.BaseDirectory}.");
    }

    private sealed record Fixture(
        QepApiFactory Factory, HttpClient Client, Guid TenantId, Guid CustomerId, Guid ProductId, Guid Vat,
        QuotationBillingAccountRequest Account);

    private static async Task<Fixture> SetUpAsync(QepApiFactory factory)
    {
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, CatalogPermissions.PriceListManage]);
        var company = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var vat = await CreateTaxRateAsync(client, tenantId, "IVA 19%", 19);
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Vela",
                taxRateId = (Guid?)vat,
                variants = new[] { new { code = Code, pricing = Pricing(119_000m, NoDiscountScales()) } },
            },
            Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var product = (await response.Content.ReadFromJsonAsync<ProductDto>(Ct))!;
        return new Fixture(
            factory, client, tenantId, customerId, product.Id, vat,
            new QuotationBillingAccountRequest(company.CompanyId, company.BankName, company.AccountNumber, company.Currency));
    }

    private static string CatalogUrl(Fixture fx) => $"/api/v1/tenants/{fx.TenantId}/catalog";

    // El PUT reemplaza el recurso entero: lo que no se pasa queda como lo dejó el alta.
    private static async Task PutProductAsync(Fixture fx, decimal cop, object[]? scales = null, Guid? taxRateId = null)
    {
        var url = $"{CatalogUrl(fx)}/products/{fx.ProductId}";
        var current = await fx.Client.GetFromJsonAsync<ProductDto>(url, Ct);
        Assert.NotNull(current);
        using var response = await fx.Client.PutAsJsonAsync(
            url,
            new
            {
                expectedVersion = current.Version,
                name = "Vela",
                taxRateId = (Guid?)(taxRateId ?? fx.Vat),
                variants = new[] { new { id = fx.ProductId, code = Code, pricing = Pricing(cop, scales ?? NoDiscountScales()) } },
            },
            Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task ToggleAsync(Fixture fx, string action)
    {
        using var response = await fx.Client.PostAsync($"{CatalogUrl(fx)}/products/{fx.ProductId}/{action}", content: null, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static MultipartFormDataContent Upload(string[] headers, string[] row)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Productos");
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
            sheet.Cell(2, column + 1).Value = row[column];
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        var file = new ByteArrayContent(stream.ToArray());
        file.Headers.ContentType = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new MultipartFormDataContent { { file, "file", "productos.xlsx" } };
    }

    private static ExternalProductDraft External(Fixture fx, decimal price) =>
        new(
            fx.TenantId,
            "shopify",
            "Gorra",
            IsActive: true,
            TaxRateId: null,
            Currency: "COP",
            [],
            [new ExternalVariantDraft("1", "GOR-903", Barcode: null, OptionValues: [], price)],
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);

    private static async Task<T> WriteAsync<T>(Fixture fx, Func<IExternalProductWriter, Task<T>> action)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IExternalProductWriter>());
    }

    private static async Task<QuotationResponse> DraftAsync(Fixture fx, decimal quantity = 1m, Guid? variantId = null)
    {
        var quotation = await CreateQuotationAsync(fx.Client, fx.TenantId, fx.CustomerId, billingAccount: fx.Account);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}/items",
            new AddQuotationItemRequest(variantId ?? fx.ProductId, quantity), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await GetAsync(fx, quotation.Id);
    }

    private static async Task<QuotationResponse> GetAsync(Fixture fx, Guid quotationId)
    {
        var quotation = await fx.Client.GetFromJsonAsync<QuotationResponse>(
            $"{QuotationsUrl(fx.TenantId)}/{quotationId}", Ct);
        Assert.NotNull(quotation);
        return quotation;
    }

    private static async Task ExportPdfAsync(Fixture fx, Guid quotationId)
    {
        using var response = await fx.Client.PostAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotationId}/pdf", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<(long Version, decimal Total)> OrderAsync(Fixture fx, Guid quotationId)
    {
        var detail = await fx.Client.GetFromJsonAsync<JsonElement>($"{QuotationsUrl(fx.TenantId)}/{quotationId}/order", Ct);
        var order = detail.GetProperty("order");
        return (order.GetProperty("version").GetInt64(), order.GetProperty("total").GetDecimal());
    }

    // Las entradas del historial sin miembro: las que escribe el sistema.
    private static async Task<IReadOnlyList<QuotationHistoryEntryDto>> SystemEditsAsync(Fixture fx, Guid quotationId)
    {
        var history = await fx.Client.GetFromJsonAsync<QuotationHistoryResponse>(
            $"{QuotationsUrl(fx.TenantId)}/{quotationId}/history", Ct);
        Assert.NotNull(history);
        return [.. history.Items.Where(item => item.EventType == "Edited" && item.MemberId is null)];
    }

    private static async Task<IReadOnlyList<string>> AuditActionsAsync(Fixture fx, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(fx.Factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message =>
            {
                using var document = JsonDocument.Parse(message.PayloadJson);
                return document.RootElement.GetProperty("action").GetString()!;
            })];

    // Primero se expanden los mensajes a filas de la cola y después se actualizan los borradores, como un tick del worker.
    private static async Task DrainAsync(QepApiFactory factory)
    {
        var events = factory.Services.GetRequiredService<QuotationsCatalogEventsProcessor>();
        while (await events.ProcessBatchAsync(Ct))
        {
        }

        var drafts = factory.Services.GetRequiredService<DraftCatalogRefreshProcessor>();
        while (await drafts.ProcessBatchAsync(Ct))
        {
        }
    }

    private static async Task<int> PendingAsync(Fixture fx)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var tenant = fx.TenantId.ToString("D");
        return (await db.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages m
                WHERE m.event_name = {ChangedEvent} AND m.payload ->> 'tenantId' = {tenant}
                  AND NOT EXISTS (SELECT 1 FROM quotations.inbox_messages i
                                  WHERE i.message_id = m.id AND i.consumer = {Consumer} AND i.processed_at IS NOT NULL)
                """)
            .ToListAsync(Ct)).Single();
    }

    // Ni mensajes sin consumir ni borradores en la cola: la sentencia no cambia nada, sólo cuenta.
    private static async Task AssertNothingPendingAsync(Fixture fx)
    {
        Assert.Equal(0, await PendingAsync(fx));
        Assert.Equal(
            0,
            await ExecuteSqlAsync(
                fx.Factory,
                $"UPDATE quotations.draft_catalog_refreshes SET attempts = attempts WHERE tenant_id = '{fx.TenantId}'"));
    }
}
