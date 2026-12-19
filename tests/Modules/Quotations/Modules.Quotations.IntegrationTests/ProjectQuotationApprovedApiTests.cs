using System.Net;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// CA-7 (spec 2026-12-15 §2): una cotización puesta en <c>Approved</c> por SQL —la escribirá la rebanada 5 de Proyectos— se lee, se
/// lista y no rompe el embudo. Un pod de esta versión tiene que poder leer el estado antes de que alguien lo escriba: el orden de
/// despliegue de la tarjeta lo exige. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationApprovedApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        Guid TenantId,
        Guid ClientId,
        ProjectQuotationDto Plan);

    // Un tenant con `projects` y `pipeline` prendidos y una cotización con plan; el cliente lee el embudo además de proyectos y
    // cotizaciones. Los permisos van por X-Permissions: el stub concede sólo los que se piden.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(
            factory, [.. ProjectManagerPermissions, "pipeline.deal.read"]);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Pipeline);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var plan = await CreateAsync(
            manager,
            tenantId,
            new
            {
                clientId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para agendar citas.",
                leadMemberId = leadId,
                estimatorMemberId = estimatorId,
                promisedOn = "2027-02-01",
            });
        return new Setup(factory, manager, tenantId, clientId, plan);
    }

    private static Task<int> ApproveAsync(QepApiFactory factory, Guid quotationId) =>
        ExecuteSqlAsync(factory, $"UPDATE quotations.quotations SET status = 'Approved' WHERE id = '{quotationId}'");

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static Guid[] IdsOf(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())];

    [Fact]
    public async Task AnApprovedPlanQuotationIsReadAndListed()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        Assert.Equal(1, await ApproveAsync(setup.Factory, setup.Plan.Id));
        var url = $"{ProjectsUrl(setup.TenantId)}/quotations";

        using var detail = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{url}/{setup.Plan.Id}", evidence: "projects_quotation_approved_seeded_detail.json");
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}?status=Approved");

        var read = await JsonOfAsync(detail);
        Assert.Equal("Approved", read.GetProperty("status").GetString());
        // Aprobada es un estado final: sin acciones de edición ni de aprobar, sólo comentar y exportar el PDF (que ya salía desde la
        // rebanada de precio: la prueba se escribió antes y quedaba en rojo en develop).
        Assert.Equal(["Comment", "ExportPdf"], read.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        var page = await JsonOfAsync(listed);
        Assert.Equal([setup.Plan.Id], IdsOf(page));
        Assert.Equal("Approved", page.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnApprovedNovemberQuotationIsListed()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);
        Assert.Equal(1, await ApproveAsync(setup.Factory, standard.Id));
        var url = QuotationsUrl(setup.TenantId);

        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}?status=Approved");
        using var all = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}?kind=All");
        using var detail = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/{standard.Id}");

        Assert.Equal([standard.Id], IdsOf(await JsonOfAsync(listed)));
        Assert.Contains(standard.Id, IdsOf(await JsonOfAsync(all)));
        Assert.Equal("Approved", (await JsonOfAsync(detail)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ThePipelineBoardIgnoresAnApprovedQuotation()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);
        Assert.Equal(1, await ApproveAsync(setup.Factory, setup.Plan.Id));
        Assert.Equal(1, await ApproveAsync(setup.Factory, standard.Id));
        var pipeline = $"/api/v1/tenants/{setup.TenantId}/pipeline";

        // Pipeline conoce las cotizaciones sólo por sus eventos: el tablero real se arma (nace en su primer acceso) y el resumen de
        // negocios del cliente responde, con las dos cotizaciones aprobadas en la base.
        using var board = await SendAsync(setup.Manager, HttpMethod.Get, $"{pipeline}/board");
        using var summary = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{pipeline}/customers/{setup.ClientId}/summary");

        await JsonOfAsync(board);
        await JsonOfAsync(summary);
    }
}
