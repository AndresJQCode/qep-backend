using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Infrastructure.Persistence;
using Npgsql;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

public sealed class PosSaleApiTests
{
    private static Task<long> SalesWithIdAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, Guid id) =>
        CountAsync(database, "SELECT count(*) FROM pos.sales WHERE id = @id", ("id", id));

    [Fact]
    public async Task TheSamePostTwiceAnswers201Then200WithOneRowAndOneNumber()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var id = Guid.CreateVersion7();
        var body = PosWorld.SaleBody(id, session.Id, world.WorkedExampleLines(), PosWorld.SplitPayments());

        var first = await world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);
        var repeat = await world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        var a = await first.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        var b = await repeat.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(a!.SaleNumber, b!.SaleNumber);
        Assert.Equal(1, await SalesWithIdAsync(database, id));
        var register = await world.Admin.GetFromJsonAsync<RegisterContextResponse>($"{world.Url}/register", TestContext.Current.CancellationToken);
        Assert.Equal(1, register!.Session!.SalesCount);
    }

    [Fact]
    public async Task TheSameIdWithAnotherQuantityIsAConflictAndTheOriginalStays()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var id = Guid.CreateVersion7();
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(id, session.Id, world.PlainLine(1m), PosWorld.CashPayment(20_000m)), TestContext.Current.CancellationToken);

        var other = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(id, session.Id, world.PlainLine(2m), PosWorld.CashPayment(30_000m)), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Contains("pos.sale.id_conflict", await other.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var original = await world.Admin.GetFromJsonAsync<PosSaleResponse>($"{world.Url}/sales/{id}", TestContext.Current.CancellationToken);
        Assert.Equal(11_900m, original!.Total);
    }

    // Spec 2026-11-17 R4: la caja de una empresa sin IVA vende al precio de lista con tasa 0; mandar la tasa del producto es
    // pos.sale.price_changed.
    [Fact]
    public async Task ASaleOfACashSessionWithoutVatHasNoTaxAndTheProductRateIsPriceChanged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database, chargesVat: false);
        var session = await world.OpenSessionAsync(world.Admin);
        object[] withoutVat =
        [
            new { variantId = world.Shampoo, quantity = 1m, discountPercentage = 0m, expectedUnitPrice = 11_900m, expectedTaxPercentage = 0 },
        ];

        var preview = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales/preview",
            new { lines = new[] { new { variantId = world.Shampoo, quantity = 1m, discountPercentage = 0m } } },
            TestContext.Current.CancellationToken);
        var stale = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)),
            TestContext.Current.CancellationToken);
        var created = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, withoutVat, PosWorld.CashPayment(20_000m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var previewed = await preview.Content.ReadFromJsonAsync<PosPreviewResponse>(TestContext.Current.CancellationToken);
        Assert.Equal((0, 0m, 11_900m), (previewed!.Lines[0].TaxPercentage, previewed.TaxAmount, previewed.Total));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        Assert.Contains("pos.sale.price_changed", await stale.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var sale = await created.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        Assert.Equal((0m, 11_900m), (sale!.TaxAmount, sale.Total));
        Assert.All(sale.Lines, line => Assert.Equal((0, 0m), (line.TaxPercentage, line.TaxAmount)));
    }

    // Spec, «Integración»: dos POST idénticos en paralelo, repetido 20 veces → cada vez una fila,
    // las dos respuestas 2xx y el mismo saleNumber. Si el planificador serializa las dos peticiones,
    // las dos salidas son repeticiones válidas (preflight F-24). El camino del choque 412/id_taken lo
    // cubren las unitarias de B10; el candado lo prueban las dos pruebas de abajo.
    [Fact]
    public async Task TwoIdenticalPostsInParallelAlwaysLeaveExactlyOneSale()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var id = Guid.CreateVersion7();
            var body = PosWorld.SaleBody(id, session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m));

            var responses = await Task.WhenAll(
                world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken),
                world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken));

            Assert.All(responses, response => Assert.True(response.IsSuccessStatusCode, $"attempt {attempt}: {response.StatusCode}"));
            var sales = await Task.WhenAll(responses.Select(response =>
                response.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken)));
            Assert.Equal(sales[0]!.SaleNumber, sales[1]!.SaleNumber);
            Assert.Equal(1, await SalesWithIdAsync(database, id));
        }

        Assert.Equal(20, await CountAsync(database, "SELECT count(*) FROM pos.sales WHERE tenant_id = @tenantId", ("tenantId", world.Tenant.TenantId)));
        var register = await world.Admin.GetFromJsonAsync<RegisterContextResponse>($"{world.Url}/register", TestContext.Current.CancellationToken);
        Assert.Equal(20, register!.Session!.SalesCount);
        Assert.Equal(PosSaleNumberFor(20), (await world.Admin.GetFromJsonAsync<PosPage<PosSaleListItemResponse>>($"{world.Url}/sales?pageSize=1", TestContext.Current.CancellationToken))!.Items[0].SaleNumber);
    }

    // Carry B10: el candado consultivo (tenantId, saleId) de CreatePosSaleHandler. Un tercero retiene
    // el candado —el «primer envío en vuelo»—, llegan el envío y su reintento con el mismo id, y
    // sólo cuando Postgres confirma que los dos están esperando se suelta. Sin esperas fijas: la
    // espera es por la condición observable (pg_locks), no por tiempo.
    [Fact]
    public async Task ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var id = Guid.CreateVersion7();
        var body = PosWorld.SaleBody(id, session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m));
        var key = PosSaleIdLock.KeyFor(world.Tenant.TenantId, id);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(TestContext.Current.CancellationToken);
        await using var holding = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var acquire = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", holder, holding))
        {
            acquire.Parameters.AddWithValue("key", key);
            await acquire.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var firstSend = world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);
        var retry = world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);

        await WaitUntilAsync(
            async () => await WaitingOnLockAsync(database, key) == 2,
            "both requests to be waiting on the sale id advisory lock",
            firstSend,
            retry);
        Assert.False(firstSend.IsCompleted);
        Assert.False(retry.IsCompleted);
        Assert.Equal(0, await SalesWithIdAsync(database, id));

        await holding.RollbackAsync(TestContext.Current.CancellationToken);
        var responses = await Task.WhenAll(firstSend, retry);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Created],
            responses.Select(response => response.StatusCode).OrderBy(status => (int)status).ToArray());
        var sales = await Task.WhenAll(responses.Select(response =>
            response.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken)));
        Assert.Equal(sales[0]!.SaleNumber, sales[1]!.SaleNumber);
        Assert.Equal(PosSaleNumberFor(1), sales[0]!.SaleNumber);
        Assert.Equal(1, await SalesWithIdAsync(database, id));
        Assert.Equal(1, await AuditCountAsync(database, world.Tenant.TenantId, "pos.sale.created"));
        var register = await world.Admin.GetFromJsonAsync<RegisterContextResponse>($"{world.Url}/register", TestContext.Current.CancellationToken);
        Assert.Equal(1, register!.Session!.SalesCount);
    }

    // Spec, decisión 55: el candado va ANTES de buscar la repetición. Aquí el primer envío queda
    // detenido DENTRO del candado (después de leer el catálogo), llega el reintento, el precio
    // cambia, y recién entonces el primero termina. El reintento debe responder 200 con la venta
    // original; si el candado se tomara después de buscar la repetición, volvería a cotizar y
    // respondería 422 pos.sale.price_changed.
    [Fact]
    public async Task TheRetryAnswers200WithTheOriginalSaleEvenIfThePriceChangedMeanwhile()
    {
        await using var database = await StartDatabaseAsync();
        var gate = new ProductLookupGate();
        using var factory = new QepApiFactory(database.GetConnectionString())
        {
            ConfigureTestServices = services => gate.Install(services),
        };
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var id = Guid.CreateVersion7();
        var body = PosWorld.SaleBody(id, session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m));
        var key = PosSaleIdLock.KeyFor(world.Tenant.TenantId, id);

        // Si una aserción falla antes de soltar la compuerta, el primer envío quedaría colgado dentro
        // del candado; el finally lo libera siempre.
        try
        {
            gate.Arm();
            var firstSend = world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            var retry = world.Admin.PostAsJsonAsync($"{world.Url}/sales", body, TestContext.Current.CancellationToken);
            await WaitUntilAsync(
                async () => await WaitingOnLockAsync(database, key) == 1,
                "the retry to be waiting on the sale id advisory lock",
                firstSend,
                retry);
            Assert.False(retry.IsCompleted);
            await ExecuteSqlAsync(database, "UPDATE catalog.product_prices SET amount = 13000 WHERE variant_id = @id AND currency = 'COP'", ("id", world.Shampoo));

            gate.Release.SetResult();
            var responses = await Task.WhenAll(firstSend, retry);

            var texts = await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
            Assert.True(responses[0].StatusCode == HttpStatusCode.Created, $"first: {responses[0].StatusCode} {texts[0]}");
            Assert.True(responses[1].StatusCode == HttpStatusCode.OK, $"retry: {responses[1].StatusCode} {texts[1]}");
            Assert.DoesNotContain("pos.sale.price_changed", texts[1], StringComparison.Ordinal);
            var original = await responses[0].Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
            var replayed = System.Text.Json.JsonSerializer.Deserialize<PosSaleResponse>(texts[1], System.Text.Json.JsonSerializerOptions.Web);
            Assert.Equal(original!.SaleNumber, replayed!.SaleNumber);
            Assert.Equal(11_900m, replayed.Total);
            Assert.Equal(1, await SalesWithIdAsync(database, id));
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }

    /// <summary>
    /// Doble de IPosProductLookup que, la primera vez que se le piden productos por id estando
    /// armado, lee el catálogo real y se detiene hasta que la prueba lo suelta: deja al primer envío
    /// dentro del candado, con los precios ya leídos.
    /// </summary>
    private sealed class ProductLookupGate
    {
        private int armed;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Interlocked.Exchange(ref armed, 1);

        public void Install(IServiceCollection services)
        {
            var original = services.Single(descriptor => descriptor.ServiceType == typeof(IPosProductLookup));
            services.Remove(original);
            services.AddScoped<IPosProductLookup>(provider => new GatedLookup(
                (IPosProductLookup)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), this));
        }

        public async Task PauseOnceAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    private sealed class GatedLookup(IPosProductLookup inner, ProductLookupGate gate) : IPosProductLookup
    {
        public Task<(IReadOnlyList<PosCatalogProductRef> Items, int Total)> SearchAsync(
            Guid tenantId, string? search, Guid? categoryId, int page, int pageSize, CancellationToken cancellationToken) =>
            inner.SearchAsync(tenantId, search, categoryId, page, pageSize, cancellationToken);

        public Task<PosProductRef?> FindByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
            inner.FindByCodeAsync(tenantId, code, cancellationToken);

        public async Task<IReadOnlyDictionary<Guid, PosProductRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
        {
            var found = await inner.FindManyAsync(tenantId, variantIds, cancellationToken);
            await gate.PauseOnceAsync(cancellationToken);
            return found;
        }
    }

    /// <summary>Sesiones de Postgres esperando el candado consultivo de esa clave (aún no concedido).</summary>
    private static Task<long> WaitingOnLockAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, long key) =>
        CountAsync(
            database,
            """
            SELECT count(*) FROM pg_locks
            WHERE locktype = 'advisory' AND objsubid = 1 AND NOT granted
              AND ((classid::bigint << 32) | objid::bigint) = @key
            """,
            ("key", key));

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition, string description, params Task<HttpResponseMessage>[] requests)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            if (timeout.IsCancellationRequested)
            {
                Assert.Fail($"Timed out waiting for {description}. Requests: " + string.Join(
                    ", ", requests.Select(request => request.IsCompleted ? request.Status + "/" + (request.IsCompletedSuccessfully ? request.Result.StatusCode : "-") : "pending")));
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }
    }

    private static string PosSaleNumberFor(int value) => $"POS-{value:D6}";

    // El ticket es el comprobante entregado: si la empresa cambia de tipo de documento con la caja
    // abierta, la venta sigue diciendo el de la apertura.
    [Fact]
    public async Task TicketKeepsDocumentTypeFrozenAtOpen()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var cityId = await EnsureCityIdAsync(world.Tenant.Seeder);

        // El PUT de la empresa exige el If-Match de su versión vigente (tarjeta gXTzsqKn): se lee la ficha justo antes.
        var companyUrl = $"/api/v1/tenants/{world.Tenant.TenantId}/companies/{world.Company.Id}";
        var current = await world.Tenant.Seeder.GetFromJsonAsync<System.Text.Json.JsonElement>(companyUrl, TestContext.Current.CancellationToken);
        using var updateRequest = new HttpRequestMessage(HttpMethod.Put, companyUrl)
        {
            Content = JsonContent.Create(
                new
                {
                    name = world.Company.Name,
                    bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber = "123456789", currency = "COP" } },
                    taxId = "1020304050",
                    country = "CO",
                    documentType = "CC",
                    cityId,
                }),
        };
        updateRequest.Headers.TryAddWithoutValidation("If-Match", $"\"{current.GetProperty("version").GetInt64()}\"");
        var update = await world.Tenant.Seeder.SendAsync(updateRequest, TestContext.Current.CancellationToken);
        update.EnsureSuccessStatusCode();
        var sold = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("NIT", sale!.Issuer.DocumentType);
        Assert.Equal(world.Company.TaxId, sale.Issuer.TaxId);
    }

    [Fact]
    public async Task CloseWithAStaleIfMatchIs412AndWithoutItIs428()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)), TestContext.Current.CancellationToken);

        using var stale = new HttpRequestMessage(HttpMethod.Post, $"{world.Url}/sessions/{session.Id}/close")
        {
            Content = JsonContent.Create(new { countedCash = 111_900m }),
        };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var conflict = await world.Admin.SendAsync(stale, TestContext.Current.CancellationToken);
        var missing = await world.Admin.PostAsJsonAsync($"{world.Url}/sessions/{session.Id}/close", new { countedCash = 111_900m }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.PreconditionFailed, conflict.StatusCode);
        Assert.Contains("concurrency.conflict", await conflict.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        Assert.Contains("precondition.if_match_required", await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VoidGivesTheMoneyBackWhileOpenAndLeavesTheSignedCountOnceClosed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var voidedId = Guid.CreateVersion7();
        var keptId = Guid.CreateVersion7();
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(voidedId, session.Id, world.WorkedExampleLines(), PosWorld.SplitPayments()), TestContext.Current.CancellationToken);
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(keptId, session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)), TestContext.Current.CancellationToken);

        var voided = await world.Admin.PostAsJsonAsync($"{world.Url}/sales/{voidedId}/void", new { reason = "Cliente se arrepintió" }, TestContext.Current.CancellationToken);
        var again = await world.Admin.PostAsJsonAsync($"{world.Url}/sales/{voidedId}/void", new { reason = "Otra vez" }, TestContext.Current.CancellationToken);
        var register = await world.Admin.GetFromJsonAsync<RegisterContextResponse>($"{world.Url}/register", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        Assert.Equal("Voided", (await voided.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken))!.Status);
        Assert.Contains("pos.sale.already_voided", await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(111_900m, register!.Session!.ExpectedCash);
        Assert.Equal(1, register.Session.VoidedCount);

        using var close = new HttpRequestMessage(HttpMethod.Post, $"{world.Url}/sessions/{session.Id}/close")
        {
            Content = JsonContent.Create(new { countedCash = 111_900m }),
        };
        close.Headers.TryAddWithoutValidation("If-Match", $"\"{register.Session.Version}\"");
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.SendAsync(close, TestContext.Current.CancellationToken)).StatusCode);

        var before = await world.Admin.GetFromJsonAsync<PosPage<PosSaleListItemResponse>>($"{world.Url}/sales", TestContext.Current.CancellationToken);
        var late = await world.Admin.PostAsJsonAsync($"{world.Url}/sales/{keptId}/void", new { reason = "Tarde" }, TestContext.Current.CancellationToken);
        var list = await world.Admin.GetFromJsonAsync<PosPage<PosSaleListItemResponse>>($"{world.Url}/sales", TestContext.Current.CancellationToken);
        var summary = await world.Admin.GetFromJsonAsync<PosSessionSummaryResponse>($"{world.Url}/sessions/{session.Id}", TestContext.Current.CancellationToken);
        var closedSessions = await world.Admin.GetFromJsonAsync<PosPage<PosSessionSummaryResponse>>($"{world.Url}/sessions?status=Closed", TestContext.Current.CancellationToken);

        var kept = before!.Items.Single(item => item.Id == keptId);
        Assert.Equal((true, (string?)null), (kept.Voidable, kept.VoidBlockedReason));
        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.DoesNotContain("pos.sale.void_session_closed", await late.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("Voided", (await late.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken))!.Status);
        Assert.Equal((false, "AlreadyVoided"), (list!.Items.Single(item => item.Id == voidedId).Voidable, list.Items.Single(item => item.Id == voidedId).VoidBlockedReason));
        Assert.Equal((false, "AlreadyVoided"), (list.Items.Single(item => item.Id == keptId).Voidable, list.Items.Single(item => item.Id == keptId).VoidBlockedReason));

        PosPaymentTotalResponse[] cashOnly = [new("Cash", 11_900m), new("Card", 0m), new("Transfer", 0m)];
        foreach (var item in new[] { summary!, Assert.Single(closedSessions!.Items) })
        {
            Assert.Equal(1, item.SalesCount);
            Assert.Equal(1, item.VoidedCount);
            Assert.Equal(11_900m, item.SalesTotal);
            Assert.Equal(cashOnly, item.PaymentTotals);
            Assert.Equal(111_900m, item.ExpectedCash);
            Assert.Equal(111_900m, item.CountedCash);
            Assert.Equal(0m, item.CashDifference);
            Assert.Equal(1, item.VoidedAfterCloseCount);
            Assert.Equal(11_900m, item.VoidedAfterCloseTotal);
            Assert.Equal(cashOnly, item.VoidedAfterClosePaymentTotals);
        }
    }

    // Auditoría en la misma transacción que el cambio, y ninguna fila si el cambio falla.
    [Fact]
    public async Task EveryOperationLeavesItsAuditRowAndAFailedSaleLeavesNone()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var saleId = Guid.CreateVersion7();
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(saleId, session.Id, world.WorkedExampleLines(), PosWorld.SplitPayments()), TestContext.Current.CancellationToken);
        var failed = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(1m)), TestContext.Current.CancellationToken);
        await world.Admin.PostAsJsonAsync($"{world.Url}/sales/{saleId}/void", new { reason = "Motivo" }, TestContext.Current.CancellationToken);

        Assert.Contains("pos.sale.payment_insufficient", await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(1, await AuditCountAsync(database, world.Tenant.TenantId, "pos.session.opened"));
        Assert.Equal(1, await AuditCountAsync(database, world.Tenant.TenantId, "pos.sale.created"));
        Assert.Equal(1, await AuditCountAsync(database, world.Tenant.TenantId, "pos.sale.voided"));
        Assert.Equal(1, await CountAsync(database,
            "SELECT count(*) FROM platform.outbox_messages WHERE payload->>'action' = 'pos.sale.created' AND payload::text LIKE '%discount:1:SH-400:10%'"));
    }

    [Fact]
    public async Task CardOnlyAndTransferOnlyCarryNoCashLineAndBadCashBodiesAre422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);

        var card = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), [new { method = "Card", amount = 11_900m }]), TestContext.Current.CancellationToken);
        var transfer = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), [new { method = "Transfer", amount = 11_900m, reference = "TRX-9" }]), TestContext.Current.CancellationToken);
        var cashWithAmount = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), [new { method = "Cash", amount = 11_900m, tendered = 20_000m }]), TestContext.Current.CancellationToken);
        var zeroWithTendered = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id,
                [new { variantId = world.Shampoo, quantity = 1m, discountPercentage = 100m, expectedUnitPrice = 11_900m, expectedTaxPercentage = 19 }],
                PosWorld.CashPayment(1_000m)), TestContext.Current.CancellationToken);
        var next = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, card.StatusCode);
        Assert.DoesNotContain((await card.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken))!.Payments, payment => payment.Method == "Cash");
        Assert.Equal(HttpStatusCode.Created, transfer.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cashWithAmount.StatusCode);
        Assert.Contains("validation.failed", await cashWithAmount.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, zeroWithTendered.StatusCode);
        Assert.Contains("pos.sale.tendered_invalid", await zeroWithTendered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        // Ni el 422 de validación ni el de dominio gastaron número.
        Assert.Equal("POS-000003", (await next.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken))!.SaleNumber);
    }

    // Decisión A (2026-10-08): 99 999 × 20 000 000 no cabe en numeric(14,2). Antes llegaba a la base,
    // Npgsql tiraba 22003 y la API respondía 500; ahora la vista previa y el POST dan el mismo 422.
    [Fact]
    public async Task ATotalThatDoesNotFitTheColumnIs422InThePreviewAndThePostNot500()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        var pricey = await CreateProductAsync(
            world.Tenant.Seeder, world.Tenant.TenantId, "MQ-01", "Maquinaria", 20_000_000m, world.Tax19);
        var id = Guid.CreateVersion7();

        var preview = await world.Admin.PostAsJsonAsync($"{world.Url}/sales/preview",
            new { lines = new[] { new { variantId = pricey, quantity = 99_999m, discountPercentage = 0m } } },
            TestContext.Current.CancellationToken);
        var sale = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(id, session.Id,
                [new { variantId = pricey, quantity = 99_999m, discountPercentage = 0m, expectedUnitPrice = 20_000_000m, expectedTaxPercentage = 19 }],
                PosWorld.CashPayment(100_000_000m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
        Assert.Contains("pos.sale.total_too_large", await preview.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sale.StatusCode);
        Assert.Contains("pos.sale.total_too_large", await sale.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(0, await SalesWithIdAsync(database, id));
    }

    // Precio igual y tasa cambiada después del preview: el total no se mueve, el desglose sí.
    [Fact]
    public async Task OnlyTheTaxRateChangedAfterThePreviewIsPriceChanged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        await ExecuteSqlAsync(database, "UPDATE catalog.products SET tax_rate_id = @tax WHERE id = @id", ("tax", world.Tax5), ("id", world.Shampoo));

        var response = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("pos.sale.price_changed", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    // Spec D9/D6: the session freezes the tenant default when it opens. An EUR session sells the EUR
    // price, refuses a product that only has COP (never a fallback), and keeps EUR after the tenant
    // default moves back to COP.
    [Fact]
    public async Task AnEurSessionSellsTheEurPriceRefusesCopOnlyProductsAndKeepsItsCurrency()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        await ExecuteSqlAsync(
            database, "UPDATE tenancy.tenants SET default_currency = 'EUR' WHERE id = @id", ("id", world.Tenant.TenantId));
        var eurProduct = await CreateProductAsync(
            world.Tenant.Seeder, world.Tenant.TenantId, "EU-01", "Crema EUR", 0m, null,
            new Dictionary<string, decimal> { ["EUR"] = 9.5m, ["COP"] = 40_000m });
        var session = await world.OpenSessionAsync(world.Admin);
        Assert.Equal("EUR", session.Currency);

        var refused = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id, world.PlainLine(), PosWorld.CashPayment(20_000m)),
            TestContext.Current.CancellationToken);
        await ExecuteSqlAsync(
            database, "UPDATE tenancy.tenants SET default_currency = 'COP' WHERE id = @id", ("id", world.Tenant.TenantId));
        var sold = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(Guid.CreateVersion7(), session.Id,
                [new { variantId = eurProduct, quantity = 2m, discountPercentage = 0m, expectedUnitPrice = 9.5m, expectedTaxPercentage = 0 }],
                PosWorld.CashPayment(20m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("pos.sale.product_price_unavailable", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(("EUR", 19m), (sale!.Currency, sale.Total));
    }

    // Spec 2026-10-27: la venta en dólares se cobra con la regla del tenant y la conserva: cambiar la regla
    // después no mueve lo que ya se cobró.
    [Fact]
    public async Task ADollarSaleUsesTheTenantRuleAndKeepsIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        await ExecuteSqlAsync(
            database, "UPDATE tenancy.tenants SET default_currency = 'USD' WHERE id = @id", ("id", world.Tenant.TenantId));
        var kit = await CreateProductAsync(
            world.Tenant.Seeder, world.Tenant.TenantId, "KIT-1", "Kit USD", 0m, null,
            new Dictionary<string, decimal> { ["USD"] = 13.19m });
        using var settings = CreateClient(
            factory, world.Tenant.OwnerUserId, world.Tenant.TenantId, "tenancy.settings.update");
        var session = await world.OpenSessionAsync(world.Admin);
        Assert.Equal("USD", session.Currency);
        (await PutRuleAsync(settings, world.Tenant.TenantId, "Up")).EnsureSuccessStatusCode();
        var id = Guid.CreateVersion7();

        var sold = await world.Admin.PostAsJsonAsync($"{world.Url}/sales",
            PosWorld.SaleBody(id, session.Id,
                [new { variantId = kit, quantity = 10m, discountPercentage = 15m, expectedUnitPrice = 13.19m, expectedTaxPercentage = 0 }],
                PosWorld.CashPayment(150m)),
            TestContext.Current.CancellationToken);
        (await PutRuleAsync(settings, world.Tenant.TenantId, "Nearest")).EnsureSuccessStatusCode();
        var read = await world.Admin.GetFromJsonAsync<PosSaleResponse>($"{world.Url}/sales/{id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<PosSaleResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(112.20m, sale!.Total);
        Assert.Equal(112.20m, read!.Total);
        Assert.Equal(19.70m, read.DiscountAmount);
        // La venta guarda la regla que usó: lo prueban las columnas, no la respuesta.
        Assert.Equal(
            1,
            await CountAsync(
                database,
                "SELECT count(*) FROM pos.sales WHERE id = @id AND price_rounding_decimals = 2 AND price_rounding_mode = 'Up'",
                ("id", id)));
    }

    // Spec 2026-11-09: un cliente sin documento (nació por WhatsApp) se vende sólo si el tenant no lo exige al facturar.
    [Fact]
    public async Task ASaleToACustomerWithoutDocumentFollowsThePolicy()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var customerId = await SeedCustomerWithoutDocumentAsync(database, world.Tenant.TenantId, "Laura de WhatsApp");
        var session = await world.OpenSessionAsync(world.Admin);
        var strictId = Guid.CreateVersion7();
        var relaxedId = Guid.CreateVersion7();

        var strict = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales", SaleToCustomer(world, session.Id, strictId, customerId), TestContext.Current.CancellationToken);
        await SetTenantCustomerFieldPolicyAsync(database, world.Tenant.TenantId, false, false, false, false);
        var relaxed = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales", SaleToCustomer(world, session.Id, relaxedId, customerId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, strict.StatusCode);
        Assert.Equal(0, await SalesWithIdAsync(database, strictId));
        Assert.Equal(HttpStatusCode.Created, relaxed.StatusCode);
        var customer = (await relaxed.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("customer");
        Assert.Equal("Laura de WhatsApp", customer.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, customer.GetProperty("identificationNumber").ValueKind);
        Assert.Equal(
            1,
            await CountAsync(
                database,
                "SELECT count(*) FROM pos.sales WHERE id = @id AND customer_id = @customerId AND customer_identification_number IS NULL",
                ("id", relaxedId),
                ("customerId", customerId)));
        var read = await world.Admin.GetAsync($"{world.Url}/sales/{relaxedId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    // Spec 2026-11-28: la venta guarda el documento del cliente tal cual (columna de 10 caracteres): DIMEX de Costa Rica cabe.
    [Fact]
    public async Task ASaleToACostaRicanCustomerKeepsTheDimexOnTheSale()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var customerId = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            database,
            """
            INSERT INTO customers.customers (id, tenant_id, name, is_active, completeness, identification_type, identification_number, country, with_retention, vat_surplus, version, created_at, updated_at)
            VALUES (@id, @tenantId, 'Residente de Costa Rica', true, 'Incomplete', 'Dimex', '155812345678', 'CR', false, false, 1, now(), now())
            """,
            ("id", customerId),
            ("tenantId", world.Tenant.TenantId));
        var session = await world.OpenSessionAsync(world.Admin);
        var saleId = Guid.CreateVersion7();

        var response = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales", SaleToCustomer(world, session.Id, saleId, customerId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            1,
            await CountAsync(
                database,
                "SELECT count(*) FROM pos.sales WHERE id = @id AND customer_identification_type = 'DIMEX' AND customer_identification_number = '155812345678'",
                ("id", saleId)));
    }

    // Review Focus 4: una venta sin número no rompe ni entra al filtro por documento.
    [Fact]
    public async Task FilteringSalesByDocumentIgnoresSalesWithoutOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        await SetTenantCustomerFieldPolicyAsync(database, world.Tenant.TenantId, false, false, false, false);
        var customerId = await SeedCustomerWithoutDocumentAsync(database, world.Tenant.TenantId, "Laura de WhatsApp");
        var session = await world.OpenSessionAsync(world.Admin);
        var withoutId = Guid.CreateVersion7();
        var identifiedId = Guid.CreateVersion7();
        var withoutDocument = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales", SaleToCustomer(world, session.Id, withoutId, customerId), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, withoutDocument.StatusCode);
        var identified = await world.Admin.PostAsJsonAsync(
            $"{world.Url}/sales", SaleToCustomer(world, session.Id, identifiedId, null), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, identified.StatusCode);
        await ExecuteSqlAsync(
            database,
            "UPDATE pos.sales SET customer_identification_number = '1020304050' WHERE id = @id",
            ("id", identifiedId));

        var filtered = await world.Admin.GetAsync($"{world.Url}/sales?customerDocument=20304", TestContext.Current.CancellationToken);
        var all = await world.Admin.GetAsync($"{world.Url}/sales", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        var items = (await filtered.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("items");
        Assert.Equal(identifiedId, Assert.Single(items.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal(
            2,
            (await all.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("items").GetArrayLength());
    }

    private static object SaleToCustomer(PosWorld world, Guid sessionId, Guid saleId, Guid? customerId) =>
        new
        {
            id = saleId,
            cashSessionId = sessionId,
            lines = world.PlainLine(),
            payments = PosWorld.CashPayment(20_000m),
            customerId,
        };

    // Un cliente que nació por WhatsApp: sin documento, incompleto (mismo SQL que PosCustomerApiTests).
    private static async Task<Guid> SeedCustomerWithoutDocumentAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, Guid tenantId, string name)
    {
        var id = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            database,
            """
            INSERT INTO customers.customers (id, tenant_id, name, is_active, completeness, whatsapp_user_id, with_retention, vat_surplus, version, created_at, updated_at)
            VALUES (@id, @tenantId, @name, true, 'Incomplete', 'CO.1', false, false, 1, now(), now())
            """,
            ("id", id),
            ("tenantId", tenantId),
            ("name", name));
        return id;
    }

    private static Task<HttpResponseMessage> PutRuleAsync(HttpClient client, Guid tenantId, string usdMode) =>
        client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/settings/price-rounding",
            new
            {
                currencies = new object[]
                {
                    new { currency = "COP", decimals = 0, mode = "Nearest" },
                    new { currency = "USD", decimals = 2, mode = usdMode },
                    new { currency = "EUR", decimals = 2, mode = "Nearest" },
                },
            },
            TestContext.Current.CancellationToken);
}
