using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.4: el purgador de Pos deja sin filas toda tabla suya de la empresa que se elimina y no toca las de
/// la otra, y la FK de la caja hacia la empresa facturadora obliga a que Companies corra después. Se siembra por la API de la caja
/// y se mira la base.
/// </summary>
public sealed class PosTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoPosRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var witness = await PosWorld.ArrangeAsync(factory, database);
        await SellAndOpenASecondSessionAsync(world);
        await SellAndOpenASecondSessionAsync(witness);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope, "pos");
        var tenantId = world.Tenant.TenantId;
        var witnessBefore = await RowsAsync(database, purger, witness.Tenant.TenantId);
        var before = await RowsAsync(database, purger, tenantId);
        // Una caja cerrada y otra abierta, con una venta pagada: sin esto la prueba afirmaría ceros sobre tablas vacías.
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));
        Assert.Equal(2, before["cash_sessions"]);

        var purged = await purger.PurgeAsync(tenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(database, purger, tenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(database, purger, witness.Tenant.TenantId));
        Assert.Equal(0, await purger.PurgeAsync(tenantId, Ct));
    }

    [Fact]
    public async Task TheCountIsTheSalePayments()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var witness = await PosWorld.ArrangeAsync(factory, database);
        var session = await world.OpenSessionAsync(world.Admin);
        // Dos pagos: tarjeta y efectivo.
        await SellAsync(world, session.Id, PosWorld.SplitPayments());
        var otherSession = await witness.OpenSessionAsync(witness.Admin);
        await SellAsync(witness, otherSession.Id, PosWorld.CashPayment(50_000m));
        using var scope = factory.Services.CreateScope();

        var counts = await PurgerOf(scope, "pos").CountAsync(world.Tenant.TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Payments = 2 }, counts);
    }

    // La caja guarda la empresa facturadora por FK RESTRICT: con las etapas respetadas, borrar la empresa después de las cajas no
    // falla; en el orden inverso, el motor la rechaza (23001) y no cambia nada.
    [Fact]
    public async Task APosCashSessionBlocksTheCompanyPurgeUntilThePosOneRan()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        await world.OpenSessionAsync(world.Admin);
        using var scope = factory.Services.CreateScope();
        var purgers = scope.ServiceProvider.GetServices<ITenantDataPurger>().ToList();
        var pos = purgers.Single(purger => purger.Source == "pos");
        var companies = purgers.Single(purger => purger.Source == "companies");
        Assert.True(companies.Stage > pos.Stage);
        var tenantId = world.Tenant.TenantId;

        var early = await Assert.ThrowsAnyAsync<Exception>(() => companies.PurgeAsync(tenantId, Ct));
        Assert.Contains("23001", early.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(database, "SELECT count(*) FROM companies.companies WHERE tenant_id = @id", ("id", tenantId)));

        foreach (var purger in purgers.Where(purger => purger.Source is "pos" or "companies").OrderBy(purger => purger.Stage))
        {
            await purger.PurgeAsync(tenantId, Ct);
        }

        Assert.Equal(0, await CountAsync(database, "SELECT count(*) FROM companies.companies WHERE tenant_id = @id", ("id", tenantId)));
        Assert.Equal(0, await CountAsync(database, "SELECT count(*) FROM pos.cash_sessions WHERE tenant_id = @id", ("id", tenantId)));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope, string source) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == source);

    /// <summary>Una caja con una venta pagada en dos medios, cerrada, y una segunda caja abierta.</summary>
    private static async Task SellAndOpenASecondSessionAsync(PosWorld world)
    {
        var session = await world.OpenSessionAsync(world.Admin);
        await SellAsync(world, session.Id, PosWorld.SplitPayments());
        var register = await world.Admin.GetFromJsonAsync<RegisterContextResponse>($"{world.Url}/register", Ct);
        using var close = new HttpRequestMessage(HttpMethod.Post, $"{world.Url}/sessions/{session.Id}/close")
        {
            Content = JsonContent.Create(new { countedCash = 100_000m, note = "Cierre de la prueba" }),
        };
        close.Headers.TryAddWithoutValidation("If-Match", $"\"{register!.Session!.Version}\"");
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.SendAsync(close, Ct)).StatusCode);
        await world.OpenSessionAsync(world.Admin);
    }

    private static async Task SellAsync(PosWorld world, Guid sessionId, object[] payments) =>
        Assert.Equal(
            HttpStatusCode.Created,
            (await world.Admin.PostAsJsonAsync(
                $"{world.Url}/sales",
                PosWorld.SaleBody(Guid.CreateVersion7(), sessionId, world.WorkedExampleLines(), payments),
                Ct)).StatusCode);

    private static async Task<Dictionary<string, long>> RowsAsync(PostgreSqlContainer database, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            // El nombre sale de la lista del propio purgador, nunca de una entrada.
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[table.Table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
