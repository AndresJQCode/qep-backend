using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La sonda con la que Quotations retiene a un usuario mientras un pedido lo referencie, contra Postgres y resuelta
/// del contenedor real, como la consulta la limpieza de usuarios huérfanos. Desde el spec 2026-10-15 el pedido tiene
/// su propio asesor y su propio historial: los dos son referencias aunque ninguna cotización apunte a la membresía.
/// </summary>
public sealed class QuotationUserReferenceProbeTests
{
    [Fact]
    public async Task TheOrderAdvisorAndTheOrderHistoryEachRetainTheUser()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var orderId = await CreateManualOrderAsync(client, tenantId);
        var stranger = Guid.CreateVersion7();

        // Sólo el asesor del pedido apunta al dueño.
        await ExecuteAsync(connectionString,
            "UPDATE quotations.orders SET converted_by = @stranger WHERE id = @order; " +
            "UPDATE quotations.order_history SET member_id = @stranger WHERE order_id = @order",
            stranger, orderId);
        var byAdvisor = await HasReferencesAsync(factory, ownerUserId);

        // Sólo el historial del pedido apunta al dueño.
        await ExecuteAsync(connectionString,
            "UPDATE quotations.order_history SET member_id = (SELECT advisor_id FROM quotations.orders WHERE id = @order) WHERE order_id = @order; " +
            "UPDATE quotations.orders SET advisor_id = @stranger WHERE id = @order",
            stranger, orderId);
        var byHistory = await HasReferencesAsync(factory, ownerUserId);

        // Ya nada apunta al dueño.
        await ExecuteAsync(connectionString,
            "UPDATE quotations.order_history SET member_id = @stranger WHERE order_id = @order",
            stranger, orderId);
        var byNothing = await HasReferencesAsync(factory, ownerUserId);

        Assert.Equal((true, true, false), (byAdvisor, byHistory, byNothing));
    }

    // Spec 2026-11-10: quien marcó pagado, preparado o archivado también referencia a la membresía.
    [Fact]
    public async Task APaidPreparedOrArchivedMarkKeepsTheMember()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var orderId = await CreateManualOrderAsync(client, tenantId);
        var stranger = Guid.CreateVersion7();
        var owner = await ScalarGuidAsync(connectionString, "SELECT advisor_id FROM quotations.orders WHERE id = @order", orderId);
        await ExecuteAsync(connectionString,
            "UPDATE quotations.orders SET advisor_id = @stranger, converted_by = @stranger WHERE id = @order; " +
            "UPDATE quotations.order_history SET member_id = @stranger WHERE order_id = @order",
            stranger, orderId);

        var results = new List<bool>();
        foreach (var column in new[] { "paid_marked_by", "prepared_by", "archived_by" })
        {
            // Acá @stranger es el dueño: sólo la columna de la vuelta apunta a él.
            await ExecuteAsync(connectionString,
                "UPDATE quotations.orders SET paid_marked_by = NULL, prepared_by = NULL, archived_by = NULL WHERE id = @order; " +
                $"UPDATE quotations.orders SET {column} = @stranger WHERE id = @order",
                owner, orderId);
            results.Add(await HasReferencesAsync(factory, ownerUserId));
        }

        Assert.Equal([true, true, true], results);
    }

    // Spec 2026-12-15 §2: el estimador de una cotización con plan (project_estimator_id) y el autor de un comentario
    // (project_quotation_comments.author_member_id) también son referencias a una membresía. Un usuario que sólo es una de las dos cosas
    // se retiene; si no, la limpieza de usuarios lo borraría con su nombre todavía en una cotización.
    [Fact]
    public async Task TheEstimatorAndTheCommentAuthorKeepTheirUser()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        using var _ = manager;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, estimatorUserId) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var (_, commenterUserId) = await SeedMemberAsync(factory, tenantId, "Otto Otro");
        var quotation = await CreateAsync(
            manager,
            tenantId,
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
            });
        using var commenter = CreateClient(
            factory, commenterUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        using var comment = await commenter.PostAsJsonAsync(
            $"{ProjectsUrl(tenantId)}/quotations/{quotation.Id}/comments",
            new { text = "Una nota.", fileIds = Array.Empty<Guid>() },
            TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.Created, comment.StatusCode);
        var stranger = Guid.CreateVersion7();

        // Sólo es estimador: ni asesor, ni creador, ni autor de ningún comentario.
        Assert.Equal(
            (true, true),
            (await HasReferencesAsync(factory, estimatorUserId), await HasReferencesAsync(factory, commenterUserId)));

        // Quitar la referencia (cada una por su columna) suelta al usuario: el control de que la sonda mira esas columnas.
        await ExecuteAsync(connectionString,
            "UPDATE quotations.quotations SET project_estimator_id = @stranger WHERE id = @order",
            stranger, quotation.Id);
        Assert.False(await HasReferencesAsync(factory, estimatorUserId));
        await ExecuteAsync(connectionString,
            "DELETE FROM quotations.project_quotation_comments WHERE quotation_id = @order",
            stranger, quotation.Id);
        Assert.False(await HasReferencesAsync(factory, commenterUserId));
    }

    private static async Task<Guid> ScalarGuidAsync(string connectionString, string sql, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("order", orderId);
        return (Guid)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task<Guid> CreateManualOrderAsync(HttpClient client, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders",
            new CreateOrderRequest(
                clientId, null, null, false, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new OrderEditItemRequest(productId, 1m)], []),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail.Order.Id;
    }

    private static async Task<bool> HasReferencesAsync(QepApiFactory factory, Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var probe = Assert.Single(
            scope.ServiceProvider.GetServices<IUserReferenceProbe>(),
            candidate => candidate.Source == "quotations");
        return await probe.HasReferencesAsync(userId, TestContext.Current.CancellationToken);
    }

    private static async Task ExecuteAsync(string connectionString, string sql, Guid stranger, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("stranger", stranger);
        command.Parameters.AddWithValue("order", orderId);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
