using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>DELETE /quotations/{quotationId}</c> (tarjeta 604, spec 2026-12-22): el contrato HTTP —204, 428, 412, 409, 403, 404—, el
/// borrado lógico, la auditoría y el evento en la misma transacción y que anular siga igual. Contra Postgres real, con datos de
/// seed del harness; los estados que el dominio no produce (un borrador con <c>sent_at</c>, un borrador con pedido) se siembran por SQL.
/// </summary>
public sealed class QuotationDeleteApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string DeletedEvent = "quotations.quotation.deleted.v1";
    private const string DeletedAudit = "quotation.quotation.deleted";
    private const string NotDeletable = "quotations.quotation.not_deletable";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string QuotationUrl(Guid tenantId, Guid quotationId) => $"{QuotationsUrl(tenantId)}/{quotationId}";

    private static Task<HttpResponseMessage> DeleteAsync(
        HttpClient client, Guid tenantId, Guid quotationId, long? version, string? evidence = null) =>
        SendAsync(
            client, HttpMethod.Delete, QuotationUrl(tenantId, quotationId), evidence: evidence, ifMatch: version?.ToString(CultureInfo.InvariantCulture));

    private static async Task<QuotationResponse> GetAsync(HttpClient client, Guid tenantId, Guid quotationId)
    {
        using var response = await SendAsync(client, HttpMethod.Get, QuotationUrl(tenantId, quotationId));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<QuotationResponse>(text, JsonSerializerOptions.Web)!;
    }

    private static async Task AssertNotFoundAsync(HttpClient client, Guid tenantId, Guid quotationId)
    {
        using var response = await SendAsync(client, HttpMethod.Get, QuotationUrl(tenantId, quotationId));
        await ProblemAsync(response, HttpStatusCode.NotFound, "quotation.quotation.not_found");
    }

    // Un borrador con cliente, cuenta de cobro y una línea: lo eliminable de punta a punta.
    private async Task<(QepApiFactory Factory, Guid TenantId, Guid OwnerUserId, HttpClient Client, QuotationResponse Draft)>
        DraftAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var draft = await CreateSendableQuotationAsync(client, tenantId, clientId);
        return (factory, tenantId, ownerUserId, client, draft);
    }

    private static async Task<QuotationResponse> AddLineAsync(HttpClient client, Guid tenantId, Guid quotationId)
    {
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var response = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotationId)}/items", new AddQuotationItemRequest(productId, 1m), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<QuotationResponse>(Ct))!;
    }

    private static async Task<IReadOnlyList<(Guid ActorId, Guid? TenantId)>> AuditOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var entries = await dbContext.AuditEntries
            .AsNoTracking()
            .Where(entry => entry.Action == DeletedAudit && entry.ResourceId == quotationId.ToString())
            .ToListAsync(Ct);
        return [.. entries.Select(entry => (entry.ActorId, entry.TenantId))];
    }

    [Fact]
    public async Task DeletingADraftAnswersNoContent()
    {
        var (_, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;

        using var response = await DeleteAsync(
            client, tenantId, draft.Id, draft.Version, "Quotations_delete_borrador_204.json");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync(Ct));
        await AssertNotFoundAsync(client, tenantId, draft.Id);
    }

    [Fact]
    public async Task DeletingWithoutIfMatchIsPreconditionRequired()
    {
        var (_, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;

        using var response = await DeleteAsync(
            client, tenantId, draft.Id, version: null, "Quotations_delete_sin_if_match_428.json");

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal(draft.Version, (await GetAsync(client, tenantId, draft.Id)).Version);
    }

    [Fact]
    public async Task DeletingWithAStaleVersionIsAConflict()
    {
        var (_, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;
        var edited = await AddLineAsync(client, tenantId, draft.Id);
        Assert.True(edited.Version > draft.Version);

        using var response = await DeleteAsync(
            client, tenantId, draft.Id, draft.Version, "Quotations_delete_version_vieja_412.json");

        await ProblemAsync(response, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        Assert.Equal(edited.Version, (await GetAsync(client, tenantId, draft.Id)).Version);
    }

    [Fact]
    public async Task DeletingASentQuotationIsNotDeletable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var sent = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);

        using var response = await DeleteAsync(
            client, tenantId, sent.Id, sent.Version, "Quotations_delete_enviada_409.json");

        await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        Assert.Equal("Sent", (await GetAsync(client, tenantId, sent.Id)).Status);
    }

    // Con `projects` prendido, el plan de proyecto es un 409 y no el 422 de ProjectPlanGuard (spec D-3); el cuerpo no lleva precio.
    [Fact]
    public async Task DeletingAQuotationWithAProjectPlanIsNotDeletable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        using var _ = manager;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var plan = await CreateAsync(
            manager, tenantId,
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
                promisedOn = "2027-02-01",
            });

        using var response = await DeleteAsync(
            manager, tenantId, plan.Id, plan.Version, "Quotations_delete_plan_proyecto_409.json");

        var problem = await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        var text = problem.GetRawText();
        Assert.DoesNotContain("price", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("total", text, StringComparison.OrdinalIgnoreCase);
        using var still = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl(tenantId)}/quotations/{plan.Id}");
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
    }

    [Fact]
    public async Task DeletingADraftWithSentAtIsNotDeletable()
    {
        var (factory, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;
        await ExecuteSqlAsync(factory, $"UPDATE quotations.quotations SET sent_at = now() WHERE id = '{draft.Id}'");

        using var response = await DeleteAsync(client, tenantId, draft.Id, draft.Version);

        await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        Assert.Equal("Draft", (await GetAsync(client, tenantId, draft.Id)).Status);
    }

    // Convertida y devuelta a Draft sin sent_at por SQL: el agregado la daría por eliminable, y lo frena el pedido que salió de ella.
    [Fact]
    public async Task DeletingADraftWithAnOrderIsNotDeletable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var sent = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var proof = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
        using var converted = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, sent.Id)}/order",
            new ConvertQuotationToOrderRequest(null, [new OrderPaymentProofRequest(proof, sent.Total)]),
            Ct);
        Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        await ExecuteSqlAsync(
            factory, $"UPDATE quotations.quotations SET status = 'Draft', sent_at = NULL WHERE id = '{sent.Id}'");
        var back = await GetAsync(client, tenantId, sent.Id);
        Assert.Equal("Draft", back.Status);

        using var response = await DeleteAsync(client, tenantId, sent.Id, back.Version);

        await ProblemAsync(response, HttpStatusCode.Conflict, NotDeletable);
        Assert.Equal("Draft", (await GetAsync(client, tenantId, sent.Id)).Status);
    }

    [Fact]
    public async Task DeletingThroughAnotherTenantIsForbidden()
    {
        var (_, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;

        using var response = await DeleteAsync(
            client, Guid.CreateVersion7(), draft.Id, draft.Version, "Quotations_delete_otro_tenant_403.json");

        await ProblemAsync(response, HttpStatusCode.Forbidden, "authorization.denied");
        Assert.Equal(draft.Version, (await GetAsync(client, tenantId, draft.Id)).Version);
    }

    [Fact]
    public async Task DeletingWithoutTheManagePermissionIsForbidden()
    {
        var (factory, tenantId, ownerUserId, client, draft) = await DraftAsync();
        using var _ = client;
        using var reader = CreateClient(
            factory, ownerUserId.ToString(), tenantId.ToString(), QuotationsPermissions.QuotationRead);

        using var response = await DeleteAsync(reader, tenantId, draft.Id, draft.Version);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(draft.Version, (await GetAsync(client, tenantId, draft.Id)).Version);
    }

    // La segunda respuesta es la de un id que ya no está (spec D-4) y no deja otra auditoría ni otro evento.
    [Fact]
    public async Task DeletingTwiceIsNotFound()
    {
        var (factory, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;
        using var first = await DeleteAsync(client, tenantId, draft.Id, draft.Version);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        using var second = await DeleteAsync(client, tenantId, draft.Id, draft.Version);

        await ProblemAsync(second, HttpStatusCode.NotFound, "quotation.quotation.not_found");
        Assert.Single(await AuditOfAsync(factory, draft.Id));
        Assert.Single(await OutboxMessagesAsync(factory, DeletedEvent));
    }

    // Sin correr workers: la auditoría ya está en audit.entries (camino atómico) y el evento ya está en el outbox.
    [Fact]
    public async Task DeletingWritesTheAuditEntryAndTheDeletedEvent()
    {
        var (factory, tenantId, ownerUserId, client, draft) = await DraftAsync();
        using var _ = client;

        using var response = await DeleteAsync(client, tenantId, draft.Id, draft.Version);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var audit = Assert.Single(await AuditOfAsync(factory, draft.Id));
        Assert.Equal((ownerUserId, (Guid?)tenantId), audit);
        var message = Assert.Single(await OutboxMessagesAsync(factory, DeletedEvent));
        Assert.Equal(draft.Id.ToString(), message.CorrelationId);
        using var payload = JsonDocument.Parse(message.PayloadJson);
        var root = payload.RootElement;
        Assert.Equal(["occurredAt", "quotationId", "tenantId"], root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(tenantId, root.GetProperty("tenantId").GetGuid());
        Assert.Equal(draft.Id, root.GetProperty("quotationId").GetGuid());
        Assert.Equal(message.OccurredAt, root.GetProperty("occurredAt").GetDateTimeOffset());
    }

    // Un guardado que falla no deja nada: ni la marca, ni la auditoría, ni el evento. El interceptor falla justo al guardar el evento.
    [Fact]
    public async Task ADeleteWhoseSaveFailsLeavesNothing()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var draft = await CreateSendableQuotationAsync(client, tenantId, clientId);
        factory.SaveFailure.FailWhenSaving = DeletedEvent;

        using var response = await DeleteAsync(client, tenantId, draft.Id, draft.Version);

        factory.SaveFailure.FailWhenSaving = null;
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(draft.Version, (await GetAsync(client, tenantId, draft.Id)).Version);
        Assert.Empty(await AuditOfAsync(factory, draft.Id));
        Assert.Empty(await OutboxMessagesAsync(factory, DeletedEvent));
    }

    // Anular no cambia (CA-9): sigue sin pedir If-Match, responde 200 y la anulada se sigue viendo en la lista.
    [Fact]
    public async Task VoidingADraftStaysAsItWas()
    {
        var (_, tenantId, _, client, draft) = await DraftAsync();
        using var _ = client;

        using var response = await SendAsync(client, HttpMethod.Post, $"{QuotationUrl(tenantId, draft.Id)}/void");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var voided = await response.Content.ReadFromJsonAsync<QuotationResponse>(Ct);
        Assert.Equal("Voided", voided!.Status);
        var page = await client.GetFromJsonAsync<QuotationsPageResponse>(QuotationsUrl(tenantId), Ct);
        var row = Assert.Single(page!.Items, item => item.Id == draft.Id);
        Assert.Equal("Voided", row.Status);
    }
}
