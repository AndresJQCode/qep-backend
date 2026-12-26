using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary><c>PUT …/billing/settings</c> (spec 2026-12-23, tarjeta 650): el orden de los errores, las reglas de la empresa que factura y lo que
/// queda guardado y auditado. La empresa y el plan son puertos hacia otros módulos, así que son dobles.</summary>
public sealed class UpdateProjectBillingSettingsHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly Guid Inactive = Guid.Parse("01900000-0000-7000-8000-000000000c12");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsCompanyLookup _companies = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    public UpdateProjectBillingSettingsHandlerTests()
    {
        _companies.Stored[Company] = new ProjectsCompanyFacts(
            Company, "QCode S.A.S.", "CO", true, true,
            [new ProjectsCompanyAccount("Bancolombia", "100", "COP"), new ProjectsCompanyAccount("Davivienda", "200", "USD")], "NIT", "901.000.000-2");
        _companies.Stored[Inactive] = new ProjectsCompanyFacts(Inactive, "Vieja S.A.S.", "CO", true, false, [], "NIT", "901.000.000-3");
    }

    private UpdateProjectBillingSettingsHandler Handler(params string[] permissions) => new(
        new FakeExecutionContext(Tenant, permissions),
        new FakeTenantModules(),
        new FakeClock(Now),
        new FakeTenantClock(Now),
        _projects,
        _settings,
        new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository()),
        _companies,
        new ProjectBillingComposer(TestChargeComposer.Create(_charges, new FakeProjectsMemberDirectory(), plans: _plans, settings: _settings, companies: _companies), _companies),
        _unitOfWork,
        _audit,
        _charges,
        new UpdateProjectBillingSettingsValidator());

    private Task<ProjectBillingDto> UpdateAsync(Project project, UpdateProjectBillingSettingsRequest request, long version = 0) =>
        Handler(ProjectsPermissions.BillingManage)
            .HandleAsync(new UpdateProjectBillingSettingsCommand(Tenant, project.Id, version, request), CancellationToken.None);

    private Project Blank()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        return project;
    }

    private Project Quoted(ProjectBillingMode mode = ProjectBillingMode.Executed, ProjectsBillingIssuer? issuer = null)
    {
        var project = Project.CreateFromQuotation(
            Tenant, "Portal", MemberId, new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty), null, Now);
        _projects.Add(project);
        // Un proyecto de precio fijo no tiene corte.
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            mode, "COP", false, [], null, [], mode == ProjectBillingMode.Fixed ? null : 15, issuer, 0);
        return project;
    }

    private static UpdateProjectBillingSettingsRequest Request(
        int? cutDay = null, Guid? company = null, ProjectBillingAccountRequest? account = null, bool? preInvoice = null,
        bool? purchaseOrder = null) =>
        new(cutDay, company, account, preInvoice, purchaseOrder);

    private static ProjectsBillingIssuer Issuer => new(Company, "Bancolombia", "100", "COP", "CO", true);

    private static ProjectsBillingIssuer IssuerWithoutAccount => new(Company, null, null, "COP", "CO", true);

    private static async Task<ProjectsDomainException> RejectsAsync(Task call) =>
        await Assert.ThrowsAsync<ProjectsDomainException>(() => call);

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var bad = Request(cutDay: 40, company: Guid.CreateVersion7());
        var missing = new UpdateProjectBillingSettingsCommand(Tenant, Guid.CreateVersion7(), 9, bad);
        var fixedProject = Quoted(ProjectBillingMode.Fixed, Issuer);

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Handler(ProjectsPermissions.Manage).HandleAsync(missing, CancellationToken.None));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Handler(ProjectsPermissions.BillingManage).HandleAsync(missing, CancellationToken.None));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => Handler(ProjectsPermissions.BillingManage)
                .HandleAsync(missing with { Request = Request() }, CancellationToken.None));
        // mode_invalid gana a la versión vieja y a la empresa mala: un proyecto de precio fijo no tiene día de corte.
        var mode = await RejectsAsync(UpdateAsync(fixedProject, Request(cutDay: 10, company: Guid.CreateVersion7()), 9));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => UpdateAsync(Blank(), Request(company: Guid.CreateVersion7()), 9));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.project.not_found", notFound.Code);
        Assert.Equal("projects.charge.mode_invalid", mode.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(true, false, "BillingCompanyId")]
    [InlineData(false, true, "BillingAccount")]
    public async Task AQuotedProjectKeepsTheCompanyOfItsQuotation(bool otherCompany, bool otherAccount, string field)
    {
        var project = Quoted(issuer: Issuer);
        var account = otherAccount ? new ProjectBillingAccountRequest("Davivienda", "200", "USD") : null;

        var error = await RejectsAsync(UpdateAsync(project, Request(company: otherCompany ? Inactive : Company, account: account)));

        Assert.Equal("projects.billing.from_quotation", error.Code);
        Assert.Equal([field], error.FieldErrors!.Keys);
    }

    [Fact]
    public async Task TheSameCompanyAsTheQuotationIsAcceptedAndNotStored()
    {
        var project = Quoted(issuer: Issuer);

        var billing = await UpdateAsync(
            project, Request(cutDay: 18, company: Company, account: new ProjectBillingAccountRequest(" bancolombia ", "100", "cop")));

        var stored = Assert.Single(_settings.Stored);
        Assert.Null(stored.BillingCompanyId);
        Assert.Null(stored.BillingAccount);
        Assert.Equal(18, stored.CutDay);
        Assert.Equal(1, billing.Version);
        Assert.Equal(18, billing.CutDay);
        Assert.Equal(new DateOnly(2027, 1, 18), billing.NextCutOn);
        Assert.Equal(new ProjectBillingCompanyDto(Company, "QCode S.A.S.", true), billing.BillingCompany);
        Assert.Equal(new ProjectBillingAccountDto("Bancolombia", "100", "COP"), billing.BillingAccount);
        // Con cuenta en la cotización no se ofrece elegir otra (tarjeta 658).
        Assert.Equal(["EditBillingSettings", "CreateChargeDraft"], billing.AllowedActions);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("inactive")]
    [InlineData("account")]
    [InlineData("currency")]
    [InlineData("noCompany")]
    public async Task ABlankProjectRejectsACompanyOrAccountThatCannotBill(string cause)
    {
        var project = Blank();
        var request = cause switch
        {
            "unknown" => Request(company: Guid.CreateVersion7()),
            "inactive" => Request(company: Inactive),
            "account" => Request(company: Company, account: new ProjectBillingAccountRequest("Bancolombia", "999", "COP")),
            "currency" => Request(company: Company, account: new ProjectBillingAccountRequest("Davivienda", "200", "USD")),
            _ => Request(account: new ProjectBillingAccountRequest("Bancolombia", "100", "COP")),
        };

        var error = await RejectsAsync(UpdateAsync(project, request));

        Assert.Equal("projects.billing.company_invalid", error.Code);
        Assert.Equal([cause is "unknown" or "inactive" ? "BillingCompanyId" : "BillingAccount"], error.FieldErrors!.Keys);
        Assert.Empty(_settings.Stored);
    }

    [Fact]
    public async Task ABlankProjectStoresTheCompanyAndTheAccountAsTheCompanyHasThem()
    {
        var billing = await UpdateAsync(
            Blank(), Request(company: Company, account: new ProjectBillingAccountRequest(" bancolombia", "100", "cop")));

        var stored = Assert.Single(_settings.Stored);
        Assert.Equal(Company, stored.BillingCompanyId);
        Assert.Equal(new ProjectBillingAccount("Bancolombia", "100", "COP"), stored.BillingAccount);
        Assert.Equal(new ProjectBillingCompanyDto(Company, "QCode S.A.S.", true), billing.BillingCompany);
        Assert.Equal(["EditBillingSettings", "ChooseBillingCompany", "CreateChargeDraft"], billing.AllowedActions);
    }

    [Fact]
    public async Task ACompanyWithoutAccountIsValidAndCanBeChangedButNotRemoved()
    {
        var project = Blank();
        await UpdateAsync(project, Request(company: Company));

        var removed = await RejectsAsync(UpdateAsync(project, Request(), 1));

        Assert.Equal("projects.charge.company_required", removed.Code);
        Assert.Equal(["BillingCompanyId"], removed.FieldErrors!.Keys);
        Assert.Equal(Company, Assert.Single(_settings.Stored).BillingCompanyId);
    }

    [Fact]
    public async Task TheSameCompanyAfterItWasDeactivatedIsStillAccepted()
    {
        var project = Blank();
        await UpdateAsync(project, Request(company: Company));
        _companies.Stored[Company] = _companies.Stored[Company] with { IsActive = false };

        var billing = await UpdateAsync(project, Request(cutDay: 5, company: Company), 1);

        Assert.Equal(2, billing.Version);
    }

    [Fact]
    public async Task TheAuditNamesTheFieldsAndAnUnchangedSaveAuditsNothing()
    {
        var project = Blank();
        await UpdateAsync(project, Request(cutDay: 10, company: Company));

        var again = await UpdateAsync(project, Request(cutDay: 10, company: Company), 1);

        Assert.Equal(1, again.Version);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.billing_settings.updated", "project", project.Id.ToString()), (entry.Action, entry.ResourceType, entry.ResourceId));
        Assert.Equal(["cutDay", "billingCompany"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task AnAbsentPreInvoiceFieldKeepsItsValue()
    {
        var project = Blank();
        var enabled = await UpdateAsync(project, Request(company: Company, preInvoice: true));

        var kept = await UpdateAsync(project, Request(company: Company), 1);
        var disabled = await UpdateAsync(project, Request(company: Company, preInvoice: false), 1);

        Assert.True(enabled.PreInvoiceEnabled);
        Assert.True(kept.PreInvoiceEnabled);
        Assert.Equal(1, kept.Version);
        Assert.False(disabled.PreInvoiceEnabled);
        Assert.Equal(2, disabled.Version);
        Assert.Equal(["billingCompany", "preInvoiceEnabled"], _audit.ChangedFields[0]);
        Assert.Equal(["preInvoiceEnabled"], _audit.ChangedFields[1]);
    }

    [Fact]
    public async Task AnAbsentPurchaseOrderFieldKeepsItsValue()
    {
        var project = Blank();
        var enabled = await UpdateAsync(project, Request(company: Company, purchaseOrder: true));

        var kept = await UpdateAsync(project, Request(company: Company), 1);
        var disabled = await UpdateAsync(project, Request(company: Company, purchaseOrder: false), 1);

        Assert.True(enabled.PurchaseOrderRequired);
        Assert.True(kept.PurchaseOrderRequired);
        Assert.Equal(1, kept.Version);
        Assert.False(disabled.PurchaseOrderRequired);
        Assert.Equal(2, disabled.Version);
        Assert.Equal(["billingCompany", "purchaseOrderRequired"], _audit.ChangedFields[0]);
        Assert.Equal(["purchaseOrderRequired"], _audit.ChangedFields[1]);
    }

    [Fact]
    public async Task AFixedProjectTurnsPreInvoicesOnButHasNoCut()
    {
        var project = Quoted(ProjectBillingMode.Fixed, Issuer);

        var billing = await UpdateAsync(project, Request(preInvoice: true));
        var day = await RejectsAsync(UpdateAsync(project, Request(cutDay: 10), 7));

        Assert.True(billing.PreInvoiceEnabled);
        Assert.Null(billing.CutDay);
        Assert.Contains("EditBillingSettings", billing.AllowedActions);
        Assert.DoesNotContain("CreateChargeDraft", billing.AllowedActions);
        Assert.Equal("projects.charge.mode_invalid", day.Code);
        Assert.Equal(["preInvoiceEnabled"], Assert.Single(_audit.ChangedFields));
    }

    [Theory]
    [InlineData(ProjectBillingMode.Executed)]
    [InlineData(ProjectBillingMode.Fixed)]
    public async Task AQuotationWithoutAccountTakesOneOfItsCompany(ProjectBillingMode mode)
    {
        var project = Quoted(mode, IssuerWithoutAccount);

        var before = await UpdateAsync(project, Request(preInvoice: true));
        var chosen = await UpdateAsync(
            project, Request(account: new ProjectBillingAccountRequest(" bancolombia", "100", "cop")), 1);

        Assert.Contains("ChooseBillingAccount", before.AllowedActions);
        Assert.Null(before.BillingAccount);
        Assert.Contains("ChooseBillingAccount", chosen.AllowedActions);
        Assert.Equal(new ProjectBillingAccountDto("Bancolombia", "100", "COP"), chosen.BillingAccount);
        var stored = Assert.Single(_settings.Stored);
        Assert.Null(stored.BillingCompanyId);
        Assert.Equal(new ProjectBillingAccount("Bancolombia", "100", "COP"), stored.BillingAccount);
    }

    [Theory]
    [InlineData("Davivienda", "200", "USD")]
    [InlineData("Bancolombia", "999", "COP")]
    public async Task AQuotationWithoutAccountRejectsOneThatIsNotOfItsCompanyAndCurrency(string bank, string number, string currency)
    {
        var project = Quoted(issuer: IssuerWithoutAccount);

        var error = await RejectsAsync(
            UpdateAsync(project, Request(account: new ProjectBillingAccountRequest(bank, number, currency))));

        Assert.Equal("projects.billing.company_invalid", error.Code);
        Assert.Equal(["BillingAccount"], error.FieldErrors!.Keys);
        Assert.Empty(_settings.Stored);
    }

    [Fact]
    public async Task SavingTheSameAccountStillCompletesAMissingOne()
    {
        var project = Quoted(issuer: IssuerWithoutAccount);
        var request = Request(account: new ProjectBillingAccountRequest("Bancolombia", "100", "COP"), preInvoice: true);
        await UpdateAsync(project, request);
        // La que nació mientras se elegía la cuenta: quedó sin ella.
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m),
            Guid.CreateVersion7(), null, Now);
        charge.GeneratePreInvoice(1, new ProjectBillingPayee(Company, null), preInvoiceRequired: true, Now);
        _charges.Stored.Add(charge);

        var billing = await UpdateAsync(project, request, 1);

        Assert.Equal(1, billing.Version);
        Assert.Equal(
            new ProjectBillingAccountDto("Bancolombia", "100", "COP"), Assert.Single(billing.Charges).PreInvoice!.BillingAccount);
        Assert.Equal("projects.pre_invoice.account_set", _audit.Entries[^1].Action);
        Assert.Equal(["billingAccount"], _audit.ChangedFields[^1]);
        Assert.Equal(2, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AQuotationWithoutAccountKeepsItsCompany()
    {
        var project = Quoted(issuer: IssuerWithoutAccount);

        var error = await RejectsAsync(UpdateAsync(project, Request(company: Inactive)));

        Assert.Equal("projects.billing.from_quotation", error.Code);
        Assert.Equal(["BillingCompanyId"], error.FieldErrors!.Keys);
    }
}
