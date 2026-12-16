using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Integrations.Application;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-3 (spec 2026-12-15 cambiar de proveedor): no se borra una conexión con facturas emitidas o por confirmar, porque se consultan con
/// ella. Por HTTP contra el esquema migrado: amarra el SQL por nombre de <c>IntegrationsConnectionInvoiceUsage</c>.
/// </summary>
public sealed class DeleteConnectionWithInvoicesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Pending")]
    [InlineData("Unknown")]
    [InlineData("Created")]
    [InlineData("Stamped")]
    [InlineData("StampRejected")]
    public async Task DeletingAConnectionWithInvoicesIsAConflictAndDeletesNothing(string status)
    {
        await using var world = await CreateWorldAsync();
        await world.SeedInvoiceAsync(world.MainConnection, status);
        var before = await ReadConnectionAsync(world, world.MainConnection);
        var secretsBefore = await SecretsAsync(world, world.MainConnection);

        var deleted = await world.DeleteConnectionAsync(
            world.MainConnection, $"delete_connection_with_invoices_{status.ToLowerInvariant()}.json");

        Assert.Equal(HttpStatusCode.Conflict, deleted.Status);
        Assert.Equal("integrations.connection.has_invoices", deleted.Body.GetProperty("code").GetString());
        var after = await ReadConnectionAsync(world, world.MainConnection);
        Assert.Equal(before.GetProperty("version").GetInt64(), after.GetProperty("version").GetInt64());
        Assert.True(secretsBefore > 0);
        Assert.Equal(secretsBefore, await SecretsAsync(world, world.MainConnection));
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString, "SELECT count(*) FROM audit.entries WHERE action = 'integrations.connection.deleted'"));
    }

    [Fact]
    public async Task DeletingAConnectionWithoutInvoicesDeletesItAsToday()
    {
        await using var world = await CreateWorldAsync();

        var deleted = await world.DeleteConnectionAsync(world.NorthConnection, "delete_connection_without_invoices.json");

        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        Assert.Equal(HttpStatusCode.NotFound, await ConnectionStatusAsync(world, world.NorthConnection));
    }

    /// <summary>El café facturando con «Siigo principal»; «Siigo norte» sin empresa.</summary>
    private static async Task<InvoicingWorld> CreateWorldAsync()
    {
        var world = await InvoicingWorld.CreateAsync();
        await world.AssignAsync(world.CafeCompany, world.MainConnection, expectedVersion: 0);
        return world;
    }

    private static async Task<JsonElement> ReadConnectionAsync(InvoicingWorld world, Guid connectionId)
    {
        using var client = world.ClientWith(IntegrationsPermissions.ConnectionRead);
        return await client.GetFromJsonAsync<JsonElement>(world.ConnectionRoute(connectionId), Ct);
    }

    private static async Task<HttpStatusCode> ConnectionStatusAsync(InvoicingWorld world, Guid connectionId)
    {
        using var client = world.ClientWith(IntegrationsPermissions.ConnectionRead);
        using var response = await client.GetAsync(new Uri(world.ConnectionRoute(connectionId), UriKind.Relative), Ct);
        return response.StatusCode;
    }

    private static Task<long> SecretsAsync(InvoicingWorld world, Guid connectionId) =>
        InvoicingApiHarness.ScalarAsync<long>(
            world.ConnectionString,
            "SELECT count(*) FROM integrations.connection_secrets WHERE connection_id = @connection",
            ("connection", connectionId));
}
