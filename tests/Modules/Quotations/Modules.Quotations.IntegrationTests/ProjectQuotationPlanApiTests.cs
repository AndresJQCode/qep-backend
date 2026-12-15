using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La cotización de proyecto con plan por HTTP (spec 2026-12-15 §2), contra Postgres real: crear, leer, editar la cabecera, la lista
/// y que sin <c>projects.manage</c> ninguna ruta devuelva precio (CA-2). Cada prueba prende <c>projects</c> en su propio tenant, así
/// que el host compartido sigue sirviendo. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationPlanApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string AuditEvent = "platform.audit.recorded.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        Guid EstimatorUserId,
        Guid Development,
        Guid Design);

    // Un tenant con el módulo prendido, un cliente activo, roles guardados («Desarrollo» y «Diseño»), el dueño como líder y un
    // estimador sembrado.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, estimatorUserId) = await SeedMemberAsync(factory, tenantId, "Estela Estimadora");
        var (development, design) = await SaveProjectRolesAsync(manager, tenantId);
        return new Setup(factory, manager, tenantId, leadId, clientId, estimatorId, estimatorUserId, development, design);
    }

    private static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    private static object CreateBody(Setup setup, Guid? estimatorId = null, Guid? leadId = null) =>
        new
        {
            clientId = setup.ClientId,
            name = "Portal de pacientes",
            clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
            leadMemberId = leadId ?? setup.LeadId,
            estimatorMemberId = estimatorId ?? setup.EstimatorId,
            promisedOn = "2027-02-01",
        };

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null, string? evidence = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{ifMatch}\""));
        }

        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static async Task<ProjectQuotationDto> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        var dto = JsonSerializer.Deserialize<ProjectQuotationDto>(text, JsonSerializerOptions.Web);
        Assert.NotNull(dto);
        return dto;
    }

    // Los DTO son records con listas: se comparan por su JSON, que es lo que viaja.
    internal static string Json(ProjectQuotationDto dto) => JsonSerializer.Serialize(dto, JsonSerializerOptions.Web);

    internal static async Task<ProjectQuotationDto> CreateAsync(HttpClient manager, Guid tenantId, object body)
    {
        using var response = await SendAsync(manager, HttpMethod.Post, QuotationsOf(tenantId), body);
        return await ReadAsync(response, HttpStatusCode.Created);
    }

    internal static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        var root = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, root.GetProperty("code").GetString());
        return root;
    }

    private static async Task<IReadOnlyList<string>> HistoryOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.QuotationHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.QuotationId == new QuotationId(quotationId))
            .OrderBy(entry => entry.EventAt)
            .Select(entry => entry.EventType.ToString())
            .ToListAsync(Ct);
    }

    private static async Task<IReadOnlyList<string>> AuditActionsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, AuditEvent))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    [Fact]
    public async Task CreatingAProjectQuotationOpensItInEstimating()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, QuotationsOf(setup.TenantId), CreateBody(setup), "projects_quotation_created.json");

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        Assert.EndsWith($"/projects/quotations/{created.Id}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Equal(("Estimating", "Draft", 1L), (created.Stage, created.Status, created.Version));
        Assert.Equal("Portal de pacientes", created.Name);
        Assert.Equal((setup.ClientId, "Verde Esencial S.A.S."), (created.ClientId, created.ClientName));
        Assert.Equal(setup.LeadId, created.LeadMemberId);
        Assert.Equal((setup.EstimatorId, "Estela Estimadora"), (created.EstimatorMemberId, created.EstimatorName));
        Assert.Equal(new DateOnly(2027, 2, 1), created.PromisedOn);
        Assert.Empty(created.Scope.Phases);
        Assert.Empty(created.Scope.Items);
        Assert.Equal((0, 0, 0m, 0), (created.Progress.Phases, created.Progress.Items, created.Progress.Hours, created.Progress.ItemsWithoutEstimate));
        Assert.Empty(created.Progress.HoursByRole);
        Assert.Equal([new ProjectPlanGapDto("ScopeEmpty", null, 1)], created.Missing);
        Assert.NotNull(created.Pricing);
        Assert.Equal(["Update", "EditScope", "SubmitScope", "Void", "Comment"], created.AllowedActions);
        Assert.StartsWith("QUO-", created.QuotationNumber, StringComparison.Ordinal);

        Assert.Equal(["Created"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.created", await AuditActionsOfAsync(setup.Factory, created.Id));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}");
        Assert.Equal(Json(created), Json(await ReadAsync(fetched, HttpStatusCode.OK)));
    }

    [Fact]
    public async Task AnEstimatorWhoIsNotAnActiveMemberIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var (suspendedId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Sergio Suspendido", state: "Suspended");

        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            QuotationsOf(setup.TenantId),
            CreateBody(setup, estimatorId: suspendedId),
            "projects_quotation_member_invalid.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.member_invalid");
        Assert.Equal(["estimatorMemberId"], problem.GetProperty("errors").EnumerateObject().Select(field => field.Name));
    }

    [Fact]
    public async Task UpdatingTheHeaderNeedsTheCurrentVersion()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        var (otherLeadId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var update = new
        {
            name = "Portal de pacientes v2",
            clientRequest = "Un portal con citas y recordatorios.",
            leadMemberId = otherLeadId,
            estimatorMemberId = setup.EstimatorId,
            promisedOn = "2027-03-01",
        };

        using var updated = await SendAsync(
            setup.Manager, HttpMethod.Put, url, update, "projects_quotation_updated.json", ifMatch: "1");
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Put, url, update);
        using var stale = await SendAsync(
            setup.Manager, HttpMethod.Put, url, update, "projects_quotation_stale_version.json", ifMatch: "1");

        var detail = await ReadAsync(updated, HttpStatusCode.OK);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);
        Assert.Equal((otherLeadId, 2L), (detail.LeadMemberId, detail.Version));
        Assert.Equal(("Portal de pacientes v2", new DateOnly(2027, 3, 1)), (detail.Name, detail.PromisedOn));
        await ProblemAsync(withoutIfMatch, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        // Lo guardado es lo que se leyó: la edición dejó su fila de historial y su auditoría, y la versión vieja no pisó nada.
        Assert.Equal(["Created", "Edited"], await HistoryOfAsync(setup.Factory, created.Id));
        Assert.Contains("quotation.project.updated", await AuditActionsOfAsync(setup.Factory, created.Id));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Equal(Json(detail), Json(await ReadAsync(fetched, HttpStatusCode.OK)));
    }

    [Fact]
    public async Task AnotherTenantIs403AndTheModuleOffIs403ModuleNotEnabled()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var created = await CreateAsync(setup.Manager, setup.TenantId, CreateBody(setup));
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);

        using var otherTenant = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{QuotationsOf(Guid.CreateVersion7())}/{created.Id}");
        using var notAPlan = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{standard.Id}");
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Projects);
        using var moduleOff = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{created.Id}");

        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");
        await ProblemAsync(notAPlan, HttpStatusCode.NotFound, "quotation.quotation.not_found");
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
    }
}
