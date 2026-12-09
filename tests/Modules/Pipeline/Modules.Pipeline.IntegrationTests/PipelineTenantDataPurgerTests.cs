using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pipeline.Api;
using Modules.Pipeline.Application;
using Npgsql;
using static Modules.Pipeline.IntegrationTests.PipelineApiHarness;

namespace Modules.Pipeline.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Pipeline deja sin filas el embudo de la empresa que se elimina, con sus negocios, su
/// historial, los pedidos y cotizaciones enlazados, los motivos y las decisiones de triage, y no toca los de la otra. Se siembra
/// por la API del embudo y por los mismos aplicadores de eventos que usa el worker.
/// </summary>
public sealed class PipelineTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoPipelineRowOfTheTenant()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var tenant = await SeedAsync(lease.Factory, connectionString);
        var witness = await SeedAsync(lease.Factory, connectionString);
        using var scope = lease.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "pipeline");
        var witnessBefore = await RowsAsync(connectionString, purger, witness);
        var before = await RowsAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    /// <summary>Un tenant con embudo provisionado, un negocio con historial, una cotización y un pedido, una decisión de triage y
    /// los motivos que nacen con el embudo. Devuelve el id del tenant.</summary>
    private static async Task<Guid> SeedAsync(WebApplicationFactory<Program> factory, string connectionString)
    {
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);

        var created = await client.PostAsJsonAsync(
            $"{PipelineUrl(tenant.TenantId)}/deals", new CreateDealRequest(customerId, "Dotación sede norte", 1_500_000m, null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var deal = (await created.Content.ReadFromJsonAsync<DealDetailDto>(Ct))!;
        var stages = (await client.GetFromJsonAsync<PipelineStagesDto>($"{PipelineUrl(tenant.TenantId)}/settings/stages", Ct))!;
        var moved = await client.PostAsJsonAsync(
            $"{PipelineUrl(tenant.TenantId)}/deals/{deal.Id}/move",
            new MoveDealRequest(stages.Stages.Single(stage => stage.Name == "Calificado").Id, deal.Version), Ct);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var applier = scope.ServiceProvider.GetRequiredService<QuotationEventApplier>();
            await applier.ApplySentAsync(
                new QuotationFact(tenant.TenantId, Guid.CreateVersion7(), "COT-1000", customerId, Guid.CreateVersion7(), 1_000m, "COP", null),
                DateTimeOffset.UtcNow, Ct);
            await applier.ApplyOrderCreatedAsync(
                new OrderFact(tenant.TenantId, Guid.CreateVersion7(), "PED-0001", customerId, Guid.CreateVersion7(), 500m, "COP", "Shopify", null),
                DateTimeOffset.UtcNow, Ct);
            await scope.ServiceProvider.GetRequiredService<IPipelineUnitOfWork>().SaveChangesAsync(Ct);
        }

        // Una decisión de triage: crear un negocio desde una conversación.
        var conversationId = await SeedConversationAsync(
            factory, connectionString, tenant.TenantId, customerId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var decided = await client.PostAsJsonAsync(
            $"{PipelineUrl(tenant.TenantId)}/triage/{conversationId}", new DecideTriageRequest("create", null, null), Ct);
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        return tenant.TenantId;
    }

    private static async Task<Dictionary<string, long>> RowsAsync(string connectionString, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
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
