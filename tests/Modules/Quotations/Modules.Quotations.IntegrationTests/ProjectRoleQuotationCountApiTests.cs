using System.Net;
using System.Text.Json;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La columna «cotizaciones» de la tabla de roles de Proyectos (spec 2026-12-15 §2, D-17), por HTTP y contra Postgres: cuenta las
/// cotizaciones con plan no anuladas que usan cada rol en alguna estimación, de una fase o suelta, y sólo las de la empresa. Vive en
/// Quotations porque el conteo es SQL sobre su tabla; Projects lo pide por un puerto. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectRoleQuotationCountApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Tenant(
        Guid TenantId, HttpClient Manager, Guid LeadId, Guid EstimatorId, Guid ClientId, Guid Development, Guid Design);

    private static async Task<Tenant> NewTenantAsync(QepApiFactory factory)
    {
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var (development, design) = await SaveProjectRolesAsync(manager, tenantId);
        return new Tenant(tenantId, manager, leadId, estimatorId, clientId, development, design);
    }

    private static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    // Una cotización con plan que estima `roleId`: en una fase (`inPhase`) o como ítem suelto.
    private static async Task<Guid> PlanUsingAsync(Tenant tenant, Guid roleId, bool inPhase, string name)
    {
        var created = await CreateAsync(
            tenant.Manager,
            tenant.TenantId,
            new
            {
                clientId = tenant.ClientId,
                name,
                clientRequest = "Un proyecto de prueba.",
                leadMemberId = tenant.LeadId,
                estimatorMemberId = tenant.EstimatorId,
                promisedOn = "2027-02-01",
            });
        var item = new
        {
            id = Guid.CreateVersion7(),
            text = "Trabajo",
            detail = (string?)null,
            estimates = new[] { new { roleId, hours = 8m } },
        };
        using var saved = await SendAsync(
            tenant.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(tenant.TenantId)}/{created.Id}/scope",
            new
            {
                phases = inPhase
                    ? new[] { new { id = Guid.CreateVersion7(), name = "Fase", optional = false, items = new[] { item } } }
                    : [],
                items = inPhase ? [] : new[] { item },
                assumptions = string.Empty,
                exclusions = string.Empty,
            },
            ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return created.Id;
    }

    private static async Task<Dictionary<string, int>> CountsAsync(Tenant tenant, string? evidence = null)
    {
        using var response = await SendAsync(
            tenant.Manager, HttpMethod.Get, $"{ProjectsUrl(tenant.TenantId)}/roles", evidence: evidence);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.EnumerateArray()
            .ToDictionary(role => role.GetProperty("name").GetString()!, role => role.GetProperty("quotationCount").GetInt32());
    }

    [Fact]
    public async Task TheRolesCountThePlanQuotationsThatUseThem()
    {
        var factory = await sharedHost.StartTestAsync();
        var tenant = await NewTenantAsync(factory);
        using var manager = tenant.Manager;
        var other = await NewTenantAsync(factory);
        using var otherManager = other.Manager;
        Assert.Equal(new Dictionary<string, int> { ["Desarrollo"] = 0, ["Diseño"] = 0 }, await CountsAsync(tenant));

        // Dos cotizaciones estiman con «Desarrollo» (una en una fase, otra suelta) y una con «Diseño».
        await PlanUsingAsync(tenant, tenant.Development, inPhase: true, "Portal de pacientes");
        var toVoid = await PlanUsingAsync(tenant, tenant.Development, inPhase: false, "Portal de citas");
        await PlanUsingAsync(tenant, tenant.Design, inPhase: true, "Marca del portal");
        // La de otra empresa no cuenta en ésta, y la suya sí cuenta en la suya.
        await PlanUsingAsync(other, other.Development, inPhase: true, "Portal ajeno");
        Assert.Equal(new Dictionary<string, int> { ["Desarrollo"] = 2, ["Diseño"] = 1 }, await CountsAsync(tenant));
        Assert.Equal(new Dictionary<string, int> { ["Desarrollo"] = 1, ["Diseño"] = 0 }, await CountsAsync(other));

        // Anular una de «Desarrollo» la saca de la cuenta.
        using var voided = await SendAsync(
            tenant.Manager, HttpMethod.Post, $"{QuotationsOf(tenant.TenantId)}/{toVoid}/void", ifMatch: "2");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        Assert.Equal(
            new Dictionary<string, int> { ["Desarrollo"] = 1, ["Diseño"] = 1 },
            await CountsAsync(tenant, "projects_roles_quotation_count.json"));
    }

    // Una cotización de plan con el mismo rol en varios ítems cuenta una vez: es cuántas cotizaciones, no cuántas estimaciones.
    [Fact]
    public async Task ARoleUsedManyTimesInOneQuotationCountsOnce()
    {
        var factory = await sharedHost.StartTestAsync();
        var tenant = await NewTenantAsync(factory);
        using var manager = tenant.Manager;
        var created = await CreateAsync(
            tenant.Manager,
            tenant.TenantId,
            new
            {
                clientId = tenant.ClientId,
                name = "Portal de pacientes",
                clientRequest = "Un proyecto de prueba.",
                leadMemberId = tenant.LeadId,
                estimatorMemberId = tenant.EstimatorId,
            });
        object Item(string text) => new
        {
            id = Guid.CreateVersion7(),
            text,
            detail = (string?)null,
            estimates = new[] { new { roleId = tenant.Development, hours = 2m } },
        };
        using var saved = await SendAsync(
            tenant.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(tenant.TenantId)}/{created.Id}/scope",
            new
            {
                phases = new[]
                {
                    new { id = Guid.CreateVersion7(), name = "Uno", optional = false, items = new[] { Item("A"), Item("B") } },
                    new { id = Guid.CreateVersion7(), name = "Dos", optional = true, items = new[] { Item("C") } },
                },
                items = new[] { Item("D") },
                assumptions = string.Empty,
                exclusions = string.Empty,
            },
            ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        Assert.Equal(new Dictionary<string, int> { ["Desarrollo"] = 1, ["Diseño"] = 0 }, await CountsAsync(tenant));
    }
}
