using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>La empresa que factura y los ajustes de cobro (spec 2026-12-23, tarjeta 650).</summary>
public sealed class ProjectBillingSettingsApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheIssuerOfAQuotedProjectIsTheOneFrozenInTheQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed);
        // La empresa deja de cobrar IVA después de la aprobación: la cotización ya lo había congelado.
        var company = Guid.Empty;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var plan = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>().FindAsync(Tenant, setup.Quotation.Id, Ct);
            company = plan!.Issuer!.CompanyId;
        }

        await ExecuteSqlAsync(factory, $"UPDATE companies.companies SET charges_vat = false WHERE id = '{company}'");

        await using var read = factory.Services.CreateAsyncScope();
        var frozen = await read.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>().FindAsync(Tenant, setup.Quotation.Id, Ct);

        Assert.Equal(new ProjectsBillingIssuer(company, "Bancolombia", "100-USD", "USD", "CO", true), frozen!.Issuer);
    }

    private static string SettingsUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/billing/settings";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid projectId, object body, string? ifMatch = "\"0\"") =>
        SendAsync(client, HttpMethod.Put, SettingsUrl(projectId), body, ifMatch: ifMatch);

    [Fact]
    public async Task TheSettingsOfABlankProjectGoAndComeBack()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        var company = await SeedCompanyAsync(factory, Tenant, accountCurrencies: ["COP"]);
        using var client = CreateBillingClient(factory);

        using var saved = await PutAsync(
            client, project,
            new { cutDay = 10, billingCompanyId = company, billingAccount = new { bankName = "Bancolombia", accountNumber = "100-COP", currency = "COP" } });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var read = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/billing");
        foreach (var body in new[] { await JsonOfAsync(saved), await JsonOfAsync(read) })
        {
            Assert.Equal(1, body.GetProperty("version").GetInt64());
            Assert.Equal(10, body.GetProperty("cutDay").GetInt32());
            Assert.Equal(company, body.GetProperty("billingCompany").GetProperty("id").GetGuid());
            Assert.True(body.GetProperty("billingCompany").GetProperty("chargesVat").GetBoolean());
            Assert.Equal("100-COP", body.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
        }

        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.billing_settings.updated", project.ToString()));
    }

    [Fact]
    public async Task ThePreInvoiceOptionGoesAndComesBack()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var project = await ProjectBillingApiTests.CreateProjectAsync(factory, setup);
        using var client = CreateBillingClient(factory);

        using var saved = await PutAsync(
            client, project,
            new { cutDay = (int?)null, billingCompanyId = (Guid?)null, billingAccount = (object?)null, preInvoiceEnabled = true });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var read = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{project}/billing");
        foreach (var body in new[] { await JsonOfAsync(saved), await JsonOfAsync(read) })
        {
            Assert.True(body.GetProperty("preInvoiceEnabled").GetBoolean());
            Assert.Equal(1, body.GetProperty("version").GetInt64());
        }
    }

    [Fact]
    public async Task AStaleOrMissingIfMatchIsRejected()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        using var client = CreateBillingClient(factory);
        var body = new { cutDay = 10, billingCompanyId = (Guid?)null, billingAccount = (object?)null };

        using var missing = await PutAsync(client, project, body, ifMatch: null);
        using var stale = await PutAsync(client, project, body, ifMatch: "\"3\"");

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        var body = new { cutDay = 10, billingCompanyId = (Guid?)null, billingAccount = (object?)null };
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await PutAsync(manager, project, body);
        using var otherTenant = await SendAsync(stranger, HttpMethod.Put, SettingsUrl(project), body, ifMatch: "\"0\"");

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
    }

    [Fact]
    public async Task BothScreensGiveTheSameCutAfterTheChange()
    {
        // Hoy es 22 de diciembre. Sin día acordado el corte es el último del mes; hoy pasa al 10, que rige desde el siguiente.
        var clock = new MutableTenantClock(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero));
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var project = await InsertBlankProjectAsync(factory, members.Lead.MembershipId);
        var story = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project}', 1, 'Reporte', 'ToDo', false, 0, now(), now())
            """);
        foreach (var (member, date) in new[] { (members.Worker.MembershipId, "2026-12-05"), (members.Lead.MembershipId, "2026-11-30") })
        {
            await ExecuteSqlAsync(
                factory,
                $"""
                INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, version, created_at, updated_at)
                VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{project}', '{story}', '{member}', '{date}', 60, 'Manual', 1, now(), now())
                """);
        }

        using var client = CreateBillingClient(factory);
        using var saved = await PutAsync(client, project, new { cutDay = 10, billingCompanyId = (Guid?)null, billingAccount = (object?)null });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var billing = await JsonOfAsync(saved);
        using var unbilled = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/unbilled-time");
        var rows = (await JsonOfAsync(unbilled)).GetProperty("items").EnumerateArray()
            .ToDictionary(row => row.GetProperty("memberId").GetGuid(), row => row.GetProperty("overdue").GetBoolean());

        Assert.Equal(10, billing.GetProperty("cutDay").GetInt32());
        Assert.Equal("2027-01-10", billing.GetProperty("nextCutOn").GetString());
        Assert.False(rows[members.Worker.MembershipId]);
        Assert.True(rows[members.Lead.MembershipId]);
    }
}
