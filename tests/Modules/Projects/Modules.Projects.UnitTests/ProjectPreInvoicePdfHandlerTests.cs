using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Pdf;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La descarga del PDF de la prefactura (tarjeta 660): el orden de los errores y cuál prefactura se imprime. Lo de punta a punta se
/// prueba contra Postgres (<c>ProjectPreInvoicePdfApiTests</c>).</summary>
public sealed class ProjectPreInvoicePdfHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "USD", false, [], null, [], null, new ProjectsBillingIssuer(Company, "Bancolombia", "100-USD", "USD", "CO", true)),
    };
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsCompanyLookup _companies = new();
    private readonly FakeProjectsCustomerLookup _customers = new();
    private readonly FakeProjectsPdfGateway _pdf = new();

    private Task<ProjectPreInvoicePdfFile> DownloadAsync(Guid projectId, Guid chargeId, params string[] permissions)
    {
        var context = new FakeExecutionContext(
            Tenant, permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var members = new FakeProjectsMemberDirectory();
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("USD"));
        var composer = TestChargeComposer.Create(_charges, members, plans: _plans, companies: _companies, settings: _settings);
        var detail = new ProjectChargeDetailComposer(
            _charges, composer, TestChargeComposer.DraftReader(plans: _plans, companies: _companies, settings: _settings, charges: _charges),
            planReader, _settings, _companies, members);
        var builder = new ProjectPreInvoiceDocumentBuilder(
            detail, _customers, _companies, new FakeProjectsTenantLogo(), new FakeTenantDirectory(), new FakeTenantClock(Now),
            new ProjectPreInvoicePdfRenderer(_pdf));
        var handler = new GetProjectPreInvoicePdfHandler(context, new FakeTenantModules(), _projects, _charges, builder);
        return handler.HandleAsync(new GetProjectPreInvoicePdfQuery(Tenant, projectId, chargeId), CancellationToken.None);
    }

    private Project Seed(Guid tenantId)
    {
        var project = Project.CreateFromQuotation(
            tenantId, "Portal", Walter, new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty), null, Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private ProjectCharge Charge(Project project)
    {
        var charge = ProjectCharge.Mark(
            project.TenantId, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(100m, 100m, 0m, 19m), Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(charge);
        return charge;
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Seed(Tenant);
        var charge = Charge(project);
        var otherCharge = Charge(Seed(Tenant));
        var foreign = Seed(Guid.CreateVersion7());

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => DownloadAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), ProjectsPermissions.Manage));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DownloadAsync(foreign.Id, charge.Id));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DownloadAsync(project.Id, otherCharge.Id));
        var noPreInvoice = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DownloadAsync(project.Id, charge.Id));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.project.not_found", noProject.Code);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("projects.pre_invoice.not_found", noPreInvoice.Code);
        Assert.Empty(_pdf.Documents);
    }

    [Fact]
    public async Task TheMostRecentPreInvoiceIsTheOnePrinted()
    {
        var project = Seed(Tenant);
        var charge = Charge(project);
        var payee = new ProjectBillingPayee(Company, null);
        charge.GeneratePreInvoice(7, payee, preInvoiceRequired: true, Now);
        charge.RespondPreInvoice(
            ProjectPreInvoiceAnswer.ChangesRequested, "Otro concepto", ProjectPreInvoiceResponder.Member, Now);
        charge.GeneratePreInvoice(8, payee, preInvoiceRequired: true, Now);

        var file = await DownloadAsync(project.Id, charge.Id);

        Assert.Equal("Prefactura-8.pdf", file.FileName);
        var document = Assert.Single(_pdf.Documents);
        Assert.Equal("8", document.Number);
        Assert.Equal("Generada", document.StatusLabel);
    }

    /// <summary>Tenancy: el nombre de la empresa de QEP y su formato regional.</summary>
    private sealed class FakeTenantDirectory : ITenantDirectory
    {
        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>("qcode");

        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("QCode");

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("America/Bogota");

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("USD");

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantStatus?>(null);

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantRegionalSettings?>(null);
    }
}
