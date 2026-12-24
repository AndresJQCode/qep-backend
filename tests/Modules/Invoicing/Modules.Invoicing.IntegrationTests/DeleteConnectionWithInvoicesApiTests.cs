using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Modules.Integrations.Application;
using Npgsql;
using Qep.Testing;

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

    [Theory]
    [InlineData("Rejected")]
    [InlineData("Failed")]
    [InlineData("Annulled")]
    public async Task InvoicesThatNeverExistedOrWereAnnulledDoNotBlock(string status)
    {
        await using var world = await CreateWorldAsync();
        await world.SeedInvoiceAsync(world.MainConnection, status);

        var deleted = await world.DeleteConnectionAsync(world.MainConnection);

        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
    }

    [Fact]
    public async Task AnInvoiceOfAnotherTenantDoesNotBlock()
    {
        await using var world = await CreateWorldAsync();
        await world.SeedInvoiceAsync(world.MainConnection, "Created", tenantId: Guid.CreateVersion7());

        var deleted = await world.DeleteConnectionAsync(world.MainConnection);

        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
    }

    /// <summary>La prueba hace de emisión en curso: sostiene el candado compartido de la asignación y guarda su factura antes de
    /// soltarlo.</summary>
    [Fact]
    public async Task ADeleteWaitsForAnIssueInCourseAndSeesItsInvoice()
    {
        await using var world = await CreateWorldAsync();
        var key = InvoicingAssignmentLock.KeyFor(world.TenantId, world.CafeCompany);
        await using var issue = await HoldAsync(world, "pg_advisory_xact_lock_shared", key);

        var deleting = world.DeleteConnectionAsync(world.MainConnection, "delete_connection_after_issue_in_course.json");
        Assert.True(await IsWaitingAsync(world, key, deleting), "the DELETE did not wait for the assignment lock");
        await world.SeedInvoiceAsync(world.MainConnection, "Pending", within: issue);
        await issue.CommitAsync(Ct);
        var deleted = await deleting;

        Assert.Equal(HttpStatusCode.Conflict, deleted.Status);
        Assert.Equal("integrations.connection.has_invoices", deleted.Body.GetProperty("code").GetString());
    }

    /// <summary>La prueba hace de reasignación en curso: con el candado exclusivo pasa la conexión a otra empresa.</summary>
    [Fact]
    public async Task ADeleteThatWaitedWhileTheConnectionMovedToAnotherCompanyIsAConflict()
    {
        await using var world = await CreateWorldAsync();
        var key = InvoicingAssignmentLock.KeyFor(world.TenantId, world.CafeCompany);
        await using var move = await HoldAsync(world, "pg_advisory_xact_lock", key);

        var deleting = world.DeleteConnectionAsync(world.MainConnection);
        Assert.True(await IsWaitingAsync(world, key, deleting), "the DELETE did not wait for the assignment lock");
        await using (var command = new NpgsqlCommand(
            "UPDATE invoicing.company_providers SET company_id = @company WHERE connection_id = @connection", move.Connection, move))
        {
            command.Parameters.AddWithValue("company", world.NorthCompany);
            command.Parameters.AddWithValue("connection", world.MainConnection);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await move.CommitAsync(Ct);
        var deleted = await deleting;

        Assert.Equal(HttpStatusCode.PreconditionFailed, deleted.Status);
        Assert.Equal("concurrency.conflict", deleted.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, await ConnectionStatusAsync(world, world.MainConnection));
    }

    /// <summary>La prueba hace de borrado en curso de «Siigo norte»: con el exclusivo de la referencia de la conexión borra la fila y
    /// confirma después. La asignación que esperaba ve que ya no existe.</summary>
    [Fact]
    public async Task AnAssignmentThatWaitedForTheDeleteOfItsConnectionIsRefused()
    {
        await using var world = await CreateWorldAsync();
        var key = IntegrationConnectionReferenceLock.Protocol.KeyFor(world.TenantId, world.NorthConnection);
        await using var delete = await HoldAsync(world, "pg_advisory_xact_lock", key);
        await using (var command = new NpgsqlCommand(
            "DELETE FROM integrations.connections WHERE id = @connection", delete.Connection, delete))
        {
            command.Parameters.AddWithValue("connection", world.NorthConnection);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var putting = world.PutProviderAsync(world.NorthCompany, world.NorthConnection, "\"0\"");
        Assert.True(await IsWaitingAsync(world, key, putting), "the PUT did not wait for the connection reference lock");
        await delete.CommitAsync(Ct);
        var (request, response) = await putting;
        await ApiEvidence.WriteAsync(
            "assign_provider_after_connection_deleted.json", request, new { connectionId = world.NorthConnection }, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await InvoicingWorld.ReadAsync(response);
        Assert.Equal("invoicing.assignment.connection_invalid", body.GetProperty("code").GetString());
        Assert.True(body.GetProperty("errors").TryGetProperty("connectionId", out _));
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString, "SELECT count(*) FROM invoicing.company_providers WHERE connection_id = @connection",
                ("connection", world.NorthConnection)));
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(
                world.ConnectionString, "SELECT count(*) FROM invoicing.invoices WHERE connection_id = @connection",
                ("connection", world.NorthConnection)));
    }

    /// <summary>La prueba hace de asignación en curso de «Siigo norte» (sin empresa al empezar el borrado): con el compartido de la
    /// referencia de la conexión guarda la fila y confirma después.</summary>
    [Fact]
    public async Task ADeleteOfAConnectionWithoutCompanyThatWaitedForAnAssignmentIsAConflict()
    {
        await using var world = await CreateWorldAsync();
        var key = IntegrationConnectionReferenceLock.Protocol.KeyFor(world.TenantId, world.NorthConnection);
        await using var assignment = await HoldAsync(world, "pg_advisory_xact_lock_shared", key);
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO invoicing.company_providers (tenant_id, company_id, provider_key, connection_id, version, created_at, updated_at)
            VALUES (@tenant, @company, 'siigo', @connection, 1, now(), now())
            """, assignment.Connection, assignment))
        {
            command.Parameters.AddWithValue("tenant", world.TenantId);
            command.Parameters.AddWithValue("company", world.NorthCompany);
            command.Parameters.AddWithValue("connection", world.NorthConnection);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var deleting = world.DeleteConnectionAsync(world.NorthConnection, "delete_connection_during_assignment.json");
        Assert.True(await IsWaitingAsync(world, key, deleting), "the DELETE did not wait for the connection reference lock");
        await assignment.CommitAsync(Ct);
        var deleted = await deleting;

        Assert.Equal(HttpStatusCode.PreconditionFailed, deleted.Status);
        Assert.Equal("concurrency.conflict", deleted.Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, await ConnectionStatusAsync(world, world.NorthConnection));
    }

    // Una transacción propia de la prueba con el candado tomado; su conexión se cierra con ella (sin pool).
    private static async Task<NpgsqlTransaction> HoldAsync(InvoicingWorld world, string lockFunction, string key)
    {
        var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(world.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT {lockFunction}(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(Ct);
        return transaction;
    }

    /// <summary>Si alguien queda en fila detrás del candado <paramref name="key"/> antes de que <paramref name="request"/> termine.</summary>
    private static async Task<bool> IsWaitingAsync(InvoicingWorld world, string key, Task request)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline && !request.IsCompleted)
        {
            var waiting = await world.UngrantedAdvisoryLocksAsync(key);
            if (waiting > 0)
            {
                return true;
            }

            await Task.Delay(50, Ct);
        }

        return false;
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
