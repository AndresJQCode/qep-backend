using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Support.IntegrationTests.SupportApiHarness;
using static Modules.Support.IntegrationTests.SupportMessagingSeed;
using static Modules.Support.IntegrationTests.SupportPublicHarness;
using static Modules.Support.IntegrationTests.SupportTicketScenario;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Borrar clientes (P1/P2, copia de <c>Loans.CustomerReferenceLockApiTests</c>): quien escribe una referencia a un cliente toma el
/// candado compartido y comprueba que el cliente exista dentro de su transacción. Acá el borrado se simula con el candado exclusivo
/// tomado a mano: el alta tiene que esperar y, al despertar, ver el cliente ya borrado (Review Focus 5). Host propio por prueba:
/// la prueba mide una espera y no puede compartir la base con otras corridas.
/// </summary>
public sealed class SupportCustomerReferenceLockApiTests
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    // Holgada a propósito: lo que mide no es la velocidad sino que la otra alta no quede bloqueada hasta que se suelte el candado.
    private static readonly TimeSpan OtherAnswerWindow = TimeSpan.FromSeconds(15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid customerId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        var key = CustomerReferenceLock.KeyFor(tenantId, customerId);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private static async Task DeleteCustomerAndCommitAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid customerId)
    {
        await using (var delete = new NpgsqlCommand("DELETE FROM customers.customers WHERE id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", customerId);
            await delete.ExecuteNonQueryAsync(Ct);
        }

        await transaction.CommitAsync(Ct);
    }

    // La fusión no borra al fusionado: lo deja inactivo y apuntando al que queda.
    private static async Task MergeCustomerAndCommitAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid merged, Guid survivor)
    {
        await using (var update = new NpgsqlCommand(
            "UPDATE customers.customers SET is_active = false, merged_into_id = @survivor, merged_at = now() WHERE id = @id",
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("id", merged);
            update.Parameters.AddWithValue("survivor", survivor);
            await update.ExecuteNonQueryAsync(Ct);
        }

        await transaction.CommitAsync(Ct);
    }

    // Espera a que el alta esté en cola por el candado del cliente: en ese punto ya resolvió al cliente, todavía activo. Si contesta antes
    // de encolarse, la prueba falla con su respuesta.
    private static async Task WaitForQueueAsync(
        string connectionString, Guid tenantId, Guid customerId, Task<HttpResponseMessage> request)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
             WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
               AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@key, 0)
            """,
            connection);
        command.Parameters.AddWithValue("key", CustomerReferenceLock.KeyFor(tenantId, customerId));
        var clock = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync(Ct))! == 0)
        {
            if (request.IsCompleted)
            {
                var early = await request;
                Assert.Fail($"The request answered before queueing: {(int)early.StatusCode} {await BodyAsync(early)}");
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The request never queued on the customer lock.");
            await Task.Delay(50, Ct);
        }
    }

    private static async Task<long> CountAsync(string connectionString, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task CreatingATicketWaitsForTheCustomerDeletionAndThenFails()
    {
        var database = await StartDatabaseAsync();
        await using var _d = database;
        using var factory = new QepApiFactory(database.GetConnectionString());
        var connectionString = database.GetConnectionString();
        var scenario = await StartAsync(factory);
        var customerId = await SeedCustomerAsync(factory, scenario.TenantId, "Novasteel SAS");
        // Calentamiento: la primera petición de una fábrica nueva tarda más que la ventana de espera, y sin él la prueba pasaría
        // aunque el candado no existiera (el alta «esperaría» por arranque en frío, no por el candado). Además siembra los tipos.
        var typeId = await scenario.TypeIdAsync("Queja");
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, scenario.TenantId, customerId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = scenario.PostAsync(Body(typeId, customerId: customerId));

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, Ct)));
        await DeleteCustomerAndCommitAsync(connection, transaction, customerId);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("support.ticket.customer_not_found", await CodeOfAsync(response));
        Assert.Equal(0, await CountAsync(connectionString, "SELECT count(*) FROM support.tickets WHERE customer_id = @id", customerId));
        // El radicado volvió con la transacción: el siguiente alta es SOP-000001.
        var next = await scenario.CreateAsync(Body(typeId));
        Assert.Equal("SOP-000001", next.GetProperty("number").GetString());
    }

    // Revisión final, m1: el alta toma el candado del cliente antes que la fila de radicados del tenant. Si lo tomara después, el
    // alta que espera a un cliente ya tendría la fila y frenaría toda otra alta del tenant hasta que el borrado terminara.
    [Fact]
    public async Task ACreationWaitingForItsCustomerDoesNotBlockTheOtherCreationsOfTheTenant()
    {
        var database = await StartDatabaseAsync();
        await using var _d = database;
        using var factory = new QepApiFactory(database.GetConnectionString());
        var connectionString = database.GetConnectionString();
        var scenario = await StartAsync(factory);
        var customerId = await SeedCustomerAsync(factory, scenario.TenantId, "Novasteel SAS");
        // Calentamiento, como en la prueba de arriba: la primera petición de una fábrica nueva tarda más que la ventana.
        var typeId = await scenario.TypeIdAsync("Queja");
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, scenario.TenantId, customerId);
        await using var _c = connection;
        await using var _t = transaction;

        var waiting = scenario.PostAsync(Body(typeId, customerId: customerId));
        Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(NoAnswerWindow, Ct)));

        var other = scenario.PostAsync(Body(typeId));
        Assert.Same(other, await Task.WhenAny(other, Task.Delay(OtherAnswerWindow, Ct)));
        var otherResponse = await other;
        Assert.True(otherResponse.StatusCode == HttpStatusCode.Created, await BodyAsync(otherResponse));
        var otherTicket = await JsonAsync(otherResponse);
        Assert.Equal("SOP-000001", otherTicket.GetProperty("number").GetString());
        Assert.False(waiting.IsCompleted);

        // Sin borrado, el que esperaba sigue y toma el radicado siguiente.
        await transaction.RollbackAsync(Ct);
        var waitingResponse = await waiting;
        Assert.True(waitingResponse.StatusCode == HttpStatusCode.Created, await BodyAsync(waitingResponse));
        var waitingTicket = await JsonAsync(waitingResponse);
        Assert.Equal("SOP-000002", waitingTicket.GetProperty("number").GetString());
        // La radicación sigue el orden del radicado: el que tomó el número después no puede figurar recibido antes.
        var otherReceived = otherTicket.GetProperty("receivedAt").GetDateTimeOffset();
        var waitingReceived = waitingTicket.GetProperty("receivedAt").GetDateTimeOffset();
        Assert.True(waitingReceived >= otherReceived, $"SOP-000002 received {waitingReceived:O}, SOP-000001 received {otherReceived:O}");
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        var database = await StartDatabaseAsync();
        await using var _d = database;
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scenario = await StartAsync(factory);
        var customerId = await SeedCustomerAsync(factory, scenario.TenantId, "Novasteel SAS");

        var response = await scenario.PostAsync(Body(await scenario.TypeIdAsync("Queja"), customerId: customerId));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await CountAsync(
            database.GetConnectionString(), "SELECT count(*) FROM support.tickets WHERE customer_id = @id", customerId));
    }

    // Aquí al cliente no lo eligió nadie: lo resolvió el sistema por el documento. Si la fusión gana, el caso se radica sin cliente, como
    // con uno inactivo, en vez de fallar sobre un campo que el formulario no tiene y con el Turnstile ya gastado.
    [Fact]
    public async Task APublicFilingWhoseCustomerIsMergedMidwayIsFiledWithoutCustomer()
    {
        await using var host = new SupportPublicHost();
        await host.InitializeAsync();
        var factory = await host.StartTestAsync();
        var tenant = NewTenantId();
        var tenantId = Guid.Parse(tenant);
        var slug = await SeedPublishedTenantAsync(factory, tenant);
        var survivorId = await SeedCustomerAsync(factory, tenantId, "Novasteel SAS");
        var mergedId = await SeedIdentifiedCustomerAsync(factory, tenantId, "Ana Gómez", "Cc", "1020304050");
        var body = NamedBody(await FirstTypeIdAsync(factory, tenant), await AnyCityIdAsync(factory), "ana@example.com");
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        using var visitor = VisitorClient(factory);
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, tenantId, mergedId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = PostJsonAsync(visitor, PublicUrl(slug, "/tickets"), body);
        await WaitForQueueAsync(connectionString, tenantId, mergedId, post);
        await MergeCustomerAndCommitAsync(connection, transaction, mergedId, survivorId);

        var response = await post;
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        Assert.Equal("SOP-000001", (await JsonAsync(response)).GetProperty("number").GetString());
        Assert.Equal(1L, await ScalarAsync(
            factory,
            """
            SELECT count(*) FROM support.tickets WHERE tenant_id = @tenant AND customer_id IS NULL
                AND requester_first_names = 'Ana' AND requester_email = 'ana@example.com'
            """,
            ("tenant", tenantId)));
    }

    // El asesor no elige al cliente de la conversación: si la fusión gana, el ticket nace sin cliente y con la foto de la conversación.
    [Fact]
    public async Task ATicketFromAConversationWhoseCustomerIsMergedMidwayIsCreatedWithoutCustomer()
    {
        var database = await StartDatabaseAsync();
        await using var _d = database;
        using var factory = new QepApiFactory(database.GetConnectionString());
        var connectionString = database.GetConnectionString();
        var scenario = await StartAsync(factory);
        var survivorId = await SeedCustomerAsync(factory, scenario.TenantId, "Novasteel SAS");
        var mergedId = await SeedCustomerAsync(factory, scenario.TenantId, "Ana Cliente", "+573009990000", "cliente@example.com");
        var conversation = await SeedConversationAsync(factory, scenario.TenantId, customerId: mergedId);
        var body = new { ticketTypeId = await scenario.TypeIdAsync("Queja"), subject = "Pedido", description = "No llegó." };
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, scenario.TenantId, mergedId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = scenario.Client.PostAsJsonAsync($"{scenario.Url}/conversations/{conversation}/tickets", body, Ct);
        await WaitForQueueAsync(connectionString, scenario.TenantId, mergedId, post);
        await MergeCustomerAndCommitAsync(connection, transaction, mergedId, survivorId);

        var response = await post;
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var ticket = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, ticket.GetProperty("customer").ValueKind);
        var requester = ticket.GetProperty("requester");
        Assert.Equal("Ana Gómez", requester.GetProperty("firstNames").GetString());
        Assert.Equal("+573001234567", requester.GetProperty("mobilePhone").GetString());
        Assert.Equal(JsonValueKind.Null, requester.GetProperty("email").ValueKind);
    }

    // La otra mitad de «igual que con un cliente inactivo»: sin cliente y sin un nombre en la conversación no hay a quién atender.
    [Fact]
    public async Task AMergeMidwayOnAConversationWithoutNameAnswersRequesterRequired()
    {
        var database = await StartDatabaseAsync();
        await using var _d = database;
        using var factory = new QepApiFactory(database.GetConnectionString());
        var connectionString = database.GetConnectionString();
        var scenario = await StartAsync(factory);
        var survivorId = await SeedCustomerAsync(factory, scenario.TenantId, "Novasteel SAS");
        var mergedId = await SeedCustomerAsync(factory, scenario.TenantId, "Ana Cliente");
        var conversation = await SeedConversationAsync(
            factory, scenario.TenantId, channel: "Instagram", customerId: mergedId, waId: null, userId: "17841400000000002",
            profileName: null);
        var body = new { ticketTypeId = await scenario.TypeIdAsync("Queja"), subject = "Pedido", description = "No llegó." };
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, scenario.TenantId, mergedId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = scenario.Client.PostAsJsonAsync($"{scenario.Url}/conversations/{conversation}/tickets", body, Ct);
        await WaitForQueueAsync(connectionString, scenario.TenantId, mergedId, post);
        await MergeCustomerAndCommitAsync(connection, transaction, mergedId, survivorId);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("support.ticket.requester_required", await CodeOfAsync(response));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM support.tickets WHERE tenant_id = @id", scenario.TenantId));
    }
}
