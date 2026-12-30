using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 903 §3.2: la cola de un borrador por fila. Préstamo propio: <c>ListDueAsync</c> lee las filas de toda la base.
/// </summary>
public sealed class DraftCatalogRefreshQueueTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EnqueuesOnlyTheLiveDraftsWithThoseVariants()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var live = await DraftAsync(fx, fx.ProductA);
        await DraftAsync(fx, fx.ProductB);
        var sent = await DraftAsync(fx, fx.ProductA);
        var voided = await DraftAsync(fx, fx.ProductA);
        var converted = await DraftAsync(fx, fx.ProductA);
        var deleted = await DraftAsync(fx, fx.ProductA);
        var project = await DraftAsync(fx, fx.ProductA);
        await SqlAsync(fx, $"UPDATE quotations.quotations SET sent_at = now() WHERE id = '{sent}'");
        await SqlAsync(fx, $"UPDATE quotations.quotations SET status = 'Voided' WHERE id = '{voided}'");
        await SqlAsync(fx, $"UPDATE quotations.quotations SET status = 'Converted' WHERE id = '{converted}'");
        await SqlAsync(fx, $"UPDATE quotations.quotations SET deleted_at = now() WHERE id = '{deleted}'");
        await SqlAsync(fx, $"UPDATE quotations.quotations SET kind = 'Project', project_stage = 'Estimating' WHERE id = '{project}'");

        var queued = await EnqueueAsync(fx, [fx.ProductA], At);

        Assert.Equal(1, queued);
        var row = Assert.Single(await DueAsync(fx, At));
        Assert.Equal((live, fx.TenantId, At, 0), (row.QuotationId, row.TenantId, row.RequestedAt, row.Attempts));
    }

    [Fact]
    public async Task ANullListEnqueuesEveryLiveDraftOfTheTenant()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var other = await SetUpAsync(lease.Factory);
        var first = await DraftAsync(fx, fx.ProductA);
        var second = await DraftAsync(fx, fx.ProductB);
        var sent = await DraftAsync(fx, fx.ProductA);
        await DraftAsync(other, other.ProductA);
        await SqlAsync(fx, $"UPDATE quotations.quotations SET sent_at = now() WHERE id = '{sent}'");

        var queued = await EnqueueAsync(fx, null, At);

        Assert.Equal(2, queued);
        Assert.Equal(
            new[] { first, second }.Order(),
            (await DueAsync(fx, At)).Select(row => row.QuotationId).Order());
    }

    [Fact]
    public async Task EnqueuingTwiceKeepsOneRowAndResetsTheAttempts()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var draft = await DraftAsync(fx, fx.ProductA);
        await EnqueueAsync(fx, [fx.ProductA], At);
        await SqlAsync(
            fx,
            $"UPDATE quotations.draft_catalog_refreshes SET attempts = 4, next_attempt_at = '2030-01-01Z' WHERE quotation_id = '{draft}'");

        await EnqueueAsync(fx, [fx.ProductA], At.AddMinutes(1));

        var row = Assert.Single(await DueAsync(fx, At.AddMinutes(1)));
        Assert.Equal((draft, At.AddMinutes(1), 0), (row.QuotationId, row.RequestedAt, row.Attempts));
    }

    [Fact]
    public async Task ABusyTenantDoesNotFillTheBatch()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var busy = Guid.CreateVersion7();
        var quiet = Guid.CreateVersion7();
        for (var index = 0; index < 60; index++)
        {
            await InsertRowAsync(fx, busy, At.AddSeconds(index - 120));
        }

        await InsertRowAsync(fx, quiet, At);

        var due = await DueAsync(fx, At);

        Assert.Single(due, row => row.TenantId == quiet);
        Assert.Equal(10, due.Count(row => row.TenantId == busy));
    }

    // Spec 917 (CA-4): con una cola larga el lote lee unas pocas filas por tenant, no toda la tabla. Base propia: la cola se llena
    // y se le calculan estadísticas.
    [Fact]
    public async Task TheBatchReadsOnlyWhatItCanTake()
    {
        await using var database = await StartDatabaseAsync();
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await RunAsync(connection, Seed(Guid.CreateVersion7(), 5_000));
        await RunAsync(connection, Seed(Guid.CreateVersion7(), 1));
        await RunAsync(connection, "ANALYZE quotations.draft_catalog_refreshes");

        var sql = DraftCatalogRefreshQueue.DueSql(At);
        var parameters = Enumerable.Range(0, sql.ArgumentCount).Select(index => (object)$"@p{index}").ToArray();
        await using var explain = new NpgsqlCommand(
            "EXPLAIN (ANALYZE, FORMAT JSON) " + string.Format(CultureInfo.InvariantCulture, sql.Format, parameters), connection);
        for (var index = 0; index < sql.ArgumentCount; index++)
        {
            explain.Parameters.AddWithValue($"p{index}", sql.GetArgument(index)!);
        }

        using var plan = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(Ct))!);

        var read = RowsRead(plan.RootElement[0].GetProperty("Plan"));
        Assert.InRange(read, 1, 99);
    }

    // Protege el resultado: seis tenants con cola larga no dejan por fuera al que tiene una sola fila, que vence de última.
    [Fact]
    public async Task TheOldestOfEachTenantComesFirst()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var busy = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        foreach (var tenant in busy)
        {
            for (var index = 0; index < 12; index++)
            {
                await InsertRowAsync(fx, tenant, At.AddSeconds(index - 120));
            }
        }

        var quiet = Guid.CreateVersion7();
        await InsertRowAsync(fx, quiet, At);
        var future = await InsertRowAsync(fx, Guid.CreateVersion7(), At.AddSeconds(1));

        var due = await DueAsync(fx, At);

        Assert.Equal(50, due.Count);
        Assert.Single(due, row => row.TenantId == quiet);
        Assert.All(due.GroupBy(row => row.TenantId), group => Assert.InRange(group.Count(), 1, 10));
        Assert.DoesNotContain(due, row => row.QuotationId == future);
    }

    // Las filas vencidas de un tenant, una por segundo hacia atrás desde At.
    private static string Seed(Guid tenantId, int rows) =>
        "INSERT INTO quotations.draft_catalog_refreshes (quotation_id, tenant_id, requested_at, next_attempt_at, attempts) " +
        $"SELECT gen_random_uuid(), '{tenantId}', at, at, 0 FROM (" +
        $"SELECT timestamptz '{At.ToString("O", CultureInfo.InvariantCulture)}' - n * interval '1 second' AS at " +
        $"FROM generate_series(1, {rows}) AS n) AS due";

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // Filas × vueltas de cada nodo del plan que lee la tabla de la cola.
    private static double RowsRead(JsonElement node)
    {
        var own = node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == "draft_catalog_refreshes"
            ? node.GetProperty("Actual Rows").GetDouble() * node.GetProperty("Actual Loops").GetDouble()
            : 0;
        return node.TryGetProperty("Plans", out var children)
            ? own + children.EnumerateArray().Sum(RowsRead)
            : own;
    }

    [Fact]
    public async Task TwoWorkersDoNotTakeTheSameRow()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var draft = await InsertRowAsync(fx, fx.TenantId, At);
        await using var first = fx.Factory.Services.CreateAsyncScope();
        await using var second = fx.Factory.Services.CreateAsyncScope();
        await using var firstTransaction = await UnitOfWork(first).BeginTransactionAsync(Ct);
        await using var secondTransaction = await UnitOfWork(second).BeginTransactionAsync(Ct);

        Assert.True(await Queue(first).TryTakeAsync(draft, Ct));
        Assert.False(await Queue(second).TryTakeAsync(draft, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
    }

    [Fact]
    public async Task ARollbackLeavesTheRow()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var draft = await InsertRowAsync(fx, fx.TenantId, At);
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            await using var transaction = await UnitOfWork(scope).BeginTransactionAsync(Ct);
            Assert.True(await Queue(scope).TryTakeAsync(draft, Ct));
        }

        Assert.Equal(draft, Assert.Single(await DueAsync(fx, At)).QuotationId);
    }

    [Fact]
    public async Task AChangeDuringTheRefreshIsQueuedAgain()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var draft = await DraftAsync(fx, fx.ProductA);
        await EnqueueAsync(fx, [fx.ProductA], At);
        await using var worker = fx.Factory.Services.CreateAsyncScope();
        await using var transaction = await UnitOfWork(worker).BeginTransactionAsync(Ct);
        Assert.True(await Queue(worker).TryTakeAsync(draft, Ct));

        var change = Task.Run(() => EnqueueAsync(fx, [fx.ProductA], At.AddMinutes(1)), Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(change.IsCompleted);
        await transaction.CommitAsync(Ct);
        await change.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var row = Assert.Single(await DueAsync(fx, At.AddMinutes(1)));
        Assert.Equal((draft, At.AddMinutes(1)), (row.QuotationId, row.RequestedAt));
    }

    [Fact]
    public async Task ALateRescheduleDoesNotDelayANewChange()
    {
        await using var lease = await RentAsync();
        var fx = await SetUpAsync(lease.Factory);
        var draft = await DraftAsync(fx, fx.ProductA);
        await EnqueueAsync(fx, [fx.ProductA], At);
        var read = Assert.Single(await DueAsync(fx, At));
        await RescheduleAsync(fx, read, At.AddMinutes(5));
        Assert.Empty(await DueAsync(fx, At));
        Assert.Equal(1, Assert.Single(await DueAsync(fx, At.AddMinutes(5))).Attempts);

        await EnqueueAsync(fx, [fx.ProductA], At.AddMinutes(1));
        await RescheduleAsync(fx, read, At.AddHours(1));

        var row = Assert.Single(await DueAsync(fx, At.AddMinutes(1)));
        Assert.Equal((draft, 0), (row.QuotationId, row.Attempts));
    }

    private sealed record Fixture(QepApiFactory Factory, HttpClient Client, Guid TenantId, Guid CustomerId, Guid ProductA, Guid ProductB);

    private static async Task<Fixture> SetUpAsync(QepApiFactory factory)
    {
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productA = await CreateProductWithScalesAsync(client, tenantId, scales: NoDiscountScales());
        var productB = await CreateProductWithScalesAsync(client, tenantId, scales: NoDiscountScales());
        return new Fixture(factory, client, tenantId, customerId, productA, productB);
    }

    private static async Task<Guid> DraftAsync(Fixture fx, Guid variantId)
    {
        var quotation = await CreateQuotationAsync(fx.Client, fx.TenantId, fx.CustomerId);
        using var response = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}/items", new AddQuotationItemRequest(variantId, 1m), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return quotation.Id;
    }

    private static async Task SqlAsync(Fixture fx, string sql) => Assert.Equal(1, await ExecuteSqlAsync(fx.Factory, sql));

    private static async Task<Guid> InsertRowAsync(Fixture fx, Guid tenantId, DateTimeOffset at)
    {
        var id = Guid.CreateVersion7();
        var stamp = at.ToString("O", CultureInfo.InvariantCulture);
        await SqlAsync(
            fx,
            "INSERT INTO quotations.draft_catalog_refreshes (quotation_id, tenant_id, requested_at, next_attempt_at, attempts) " +
            $"VALUES ('{id}', '{tenantId}', '{stamp}', '{stamp}', 0)");
        return id;
    }

    private static IDraftCatalogRefreshQueue Queue(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IDraftCatalogRefreshQueue>();

    private static IQuotationsUnitOfWork UnitOfWork(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>();

    private static async Task<int> EnqueueAsync(Fixture fx, IReadOnlyList<Guid>? variantIds, DateTimeOffset at)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await Queue(scope).EnqueueAsync(fx.TenantId, variantIds, at, Ct);
    }

    private static async Task<IReadOnlyList<DraftCatalogRefresh>> DueAsync(Fixture fx, DateTimeOffset at)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await Queue(scope).ListDueAsync(at, Ct);
    }

    private static async Task RescheduleAsync(Fixture fx, DraftCatalogRefresh failed, DateTimeOffset next)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await Queue(scope).RescheduleAsync(failed, next, Ct);
    }
}
