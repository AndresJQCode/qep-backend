using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Modules.Customers.Application;
using Modules.Projects.Application;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19 (proyecto en blanco), paso 7: un proyecto en blanco guarda una referencia al cliente que nadie más protege, así que
/// guardar un proyecto toma el candado compartido del cliente (como Préstamos y Agenda) y el borrado de clientes lo cuenta como motivo
/// <c>projects</c>. El borrado se simula con el candado exclusivo tomado a mano; la fusión (spec 2026-12-21) corre por su ruta real, puesta en
/// cola detrás de ese candado. Los esperados son literales del seed («Clínica Norte»,
/// <c>["projects"]</c>), no lo que calcula el código.</summary>
public sealed class ProjectsCustomerReferencesApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid customerId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", CustomerReferenceLock.KeyFor(tenantId, customerId));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (connection, transaction);
    }

    private static async Task DeleteCustomerAndCommitAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid customerId)
    {
        await using (var delete = new NpgsqlCommand(
            "DELETE FROM customers.customers WHERE id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", customerId);
            await delete.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> ProjectsOfCustomerAsync(string connectionString, Guid customerId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM projects.projects WHERE customer_id = @id", connection);
        command.Parameters.AddWithValue("id", customerId);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static object BlankBody(Guid customerId, Guid responsibleMemberId) =>
        new { name = "Mantenimiento del portal", customerId, responsibleMemberId };

    [Fact]
    public async Task CreatingABlankProjectWaitsForTheDeletionAndThenFails()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var connectionString = database.GetConnectionString();
        var members = await SeedMembersAsync(factory);
        using var manager = CreateManager(factory);
        var customerId = await SeedCustomerAsync(factory, Tenant, "Clínica Norte");
        // Calentamiento: la primera petición de una fábrica nueva tarda más que la ventana de espera, y sin él la prueba pasaría aunque el
        // candado no existiera (la escritura «esperaría» por arranque en frío, no por el candado).
        using (var warmUp = await SendAsync(manager, HttpMethod.Get, ProjectsUrl()))
        {
            warmUp.EnsureSuccessStatusCode();
        }

        var (connection, transaction) = await HoldExclusiveAsync(connectionString, Tenant, customerId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = CreateBlankProjectAsync(manager, BlankBody(customerId, members.Worker.MembershipId));

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, TestContext.Current.CancellationToken)));
        await DeleteCustomerAndCommitAsync(connection, transaction, customerId);

        using var response = await post;
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("projects.project.customer_not_found", code);
        Assert.Equal(["customerId"], errors.Keys);
        Assert.Equal(0, await ProjectsOfCustomerAsync(connectionString, customerId));
    }

    /// <summary>Manda la fusión real (<c>POST …/customers/{id}/merge</c>) con la versión de su vista previa.</summary>
    private static async Task<Task<HttpResponseMessage>> SendMergeAsync(HttpClient client, Guid survivor, Guid merged)
    {
        var customersUrl = $"/api/v1/tenants/{TenantId}/customers/{survivor}";
        using var preview = await SendAsync(client, HttpMethod.Get, $"{customersUrl}/merge-preview?mergedCustomerIds={merged}");
        Assert.True(preview.StatusCode == HttpStatusCode.OK, $"{(int)preview.StatusCode}: {await BodyAsync(preview)}");
        var version = JsonDocument.Parse(await BodyAsync(preview)).RootElement.GetProperty("survivor").GetProperty("version").GetInt64();
        return SendAsync(
            client, HttpMethod.Post, $"{customersUrl}/merge", new { mergedCustomerIds = new[] { merged } }, ifMatch: $"\"{version}\"");
    }

    /// <summary>Espera a que <paramref name="count"/> transacciones estén en cola por el candado del cliente: así el orden de la carrera no
    /// depende de cuánto tarde cada petición. Si <paramref name="request"/> contesta antes de encolarse, la prueba falla con su respuesta.</summary>
    private static async Task WaitForQueueAsync(
        string connectionString, Guid tenantId, Guid customerId, long count, Task<HttpResponseMessage> request)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
             WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
               AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@key, 0)
            """,
            connection);
        command.Parameters.AddWithValue("key", CustomerReferenceLock.KeyFor(tenantId, customerId));
        var clock = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))! < count)
        {
            if (request.IsCompleted)
            {
                using var early = await request;
                Assert.Fail($"The request answered before queueing: {(int)early.StatusCode} {await BodyAsync(early)}");
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The request never queued on the customer lock.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    // La fusión no borra al fusionado: lo deja inactivo. El alta pasó su comprobación previa con el cliente todavía activo y espera detrás de
    // la fusión; al despertar tiene que ver que ya no puede apuntar a él (CA-1).
    [Fact]
    public async Task CreatingABlankProjectWhileItsCustomerIsMergedFails()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var connectionString = database.GetConnectionString();
        var members = await SeedMembersAsync(factory);
        using var manager = CreateManager(factory);
        using var customers = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead, CustomersPermissions.CustomerMerge);
        var survivorId = await SeedCustomerAsync(factory, Tenant, "Clínica Norte");
        var mergedId = await SeedCustomerAsync(factory, Tenant, "Clinica del Norte");
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, Tenant, mergedId);
        await using var _c = connection;
        await using var _t = transaction;

        var merge = await SendMergeAsync(customers, survivorId, mergedId);
        await WaitForQueueAsync(connectionString, Tenant, mergedId, 1, merge);
        var post = CreateBlankProjectAsync(
            manager, BlankBody(mergedId, members.Worker.MembershipId), "projects_create_blank_customer_merged.json");
        await WaitForQueueAsync(connectionString, Tenant, mergedId, 2, post);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        using var mergeResponse = await merge;
        Assert.True(mergeResponse.StatusCode == HttpStatusCode.OK, $"{(int)mergeResponse.StatusCode}: {await BodyAsync(mergeResponse)}");
        using var response = await post;
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.project.customer_not_found", code);
        Assert.Equal(["customerId"], errors.Keys);
        Assert.Equal(0, await ProjectsOfCustomerAsync(connectionString, mergedId));
        Assert.Equal(0, await ProjectsOfCustomerAsync(connectionString, survivorId));
    }

    // La cotización aprobada no tiene campo de cliente: el primer intento pierde contra la fusión, y como la fusión ya movió la cotización al
    // cliente que queda, reintentar crea el proyecto con él.
    [Fact]
    public async Task AQuotationWhoseCustomerWasMergedMidwayWorksOnRetry()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var connectionString = database.GetConnectionString();
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var customers = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead, CustomersPermissions.CustomerMerge);
        // La fusión exige que el que queda sea una ficha completa si el fusionado lo es: los dos se crean por la API de clientes.
        var survivorId = await CreateCustomerAsync(setup.Lead);
        var body = new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId };
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, Tenant, setup.CustomerId);
        await using var _c = connection;
        await using var _t = transaction;

        var merge = await SendMergeAsync(customers, survivorId, setup.CustomerId);
        await WaitForQueueAsync(connectionString, Tenant, setup.CustomerId, 1, merge);
        var post = SendAsync(manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation", body);
        await WaitForQueueAsync(connectionString, Tenant, setup.CustomerId, 2, post);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        using var mergeResponse = await merge;
        Assert.True(mergeResponse.StatusCode == HttpStatusCode.OK, $"{(int)mergeResponse.StatusCode}: {await BodyAsync(mergeResponse)}");
        using var first = await post;
        Assert.True(first.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)first.StatusCode}: {await BodyAsync(first)}");
        var (code, errors) = await ProblemOfAsync(first);
        Assert.Equal("projects.project.customer_not_found", code);
        Assert.Equal(["quotationId"], errors.Keys);

        using var retry = await SendAsync(manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation", body);
        Assert.True(retry.StatusCode == HttpStatusCode.Created, $"{(int)retry.StatusCode}: {await BodyAsync(retry)}");
        Assert.Equal(survivorId, JsonDocument.Parse(await BodyAsync(retry)).RootElement.GetProperty("customerId").GetGuid());
    }

    [Fact]
    public async Task WithoutADeletionTheProjectIsSaved()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var members = await SeedMembersAsync(factory);
        using var manager = CreateManager(factory);
        var customerId = await SeedCustomerAsync(factory, Tenant, "Clínica Norte");

        using var response = await CreateBlankProjectAsync(manager, BlankBody(customerId, members.Worker.MembershipId));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await ProjectsOfCustomerAsync(database.GetConnectionString(), customerId));
    }

    [Fact]
    public async Task ACustomerWithABlankProjectCannotBeDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _d = database;
        using var _f = factory;
        var members = await SeedMembersAsync(factory);
        using var manager = CreateManager(factory);
        var customerId = await SeedCustomerAsync(factory, Tenant, "Clínica Norte");
        using (var created = await CreateBlankProjectAsync(manager, BlankBody(customerId, members.Worker.MembershipId)))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using var customers = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead, CustomersPermissions.CustomerDelete);
        using var response = await SendAsync(
            customers, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/customers/bulk-delete",
            new { customerIds = new[] { customerId } }, "projects_customer_delete_blocked.json");

        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        var result = JsonDocument.Parse(text).RootElement;
        Assert.Equal(0, result.GetProperty("deleted").GetArrayLength());
        Assert.Equal(0, result.GetProperty("notFound").GetArrayLength());
        var blocked = Assert.Single(result.GetProperty("blocked").EnumerateArray());
        Assert.Equal(customerId, blocked.GetProperty("customerId").GetGuid());
        Assert.Equal("Clínica Norte", blocked.GetProperty("name").GetString());
        Assert.Equal(["projects"], blocked.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()));
        using var still = await customers.GetAsync(
            $"/api/v1/tenants/{TenantId}/customers/{customerId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
    }
}
