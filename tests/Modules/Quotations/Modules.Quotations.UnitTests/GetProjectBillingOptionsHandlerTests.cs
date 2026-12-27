using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Las empresas y cuentas que «Precio y pagos» de una cotización de proyecto ofrece (tarjeta 880).</summary>
public sealed class GetProjectBillingOptionsHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Azul = Guid.CreateVersion7();
    private static readonly Guid Verde = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Las empresas son de <see cref="TenantId"/>: otro tenant no tiene ninguna.</summary>
    private sealed class StubBillingOptions(params ProjectQuotationBillingCompanyOption[] companies)
        : IProjectQuotationBillingOptions
    {
        public Task<IReadOnlyList<ProjectQuotationBillingCompanyOption>> ListAsync(
            Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProjectQuotationBillingCompanyOption>>(tenantId == TenantId ? companies : []);
    }

    private static ProjectQuotationBillingCompanyOption Company(
        Guid id, string name, params ProjectQuotationBillingAccountOption[] accounts) => new(id, name, accounts);

    private static ProjectQuotationBillingAccountOption Account(string accountNumber, string currency = "COP") =>
        new("Bancolombia", accountNumber, currency);

    private static Quotation Estimating() =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0009", Guid.CreateVersion7(), new MemberId(Guid.CreateVersion7()),
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", Guid.CreateVersion7(), null),
            "COP", false, [], new MemberId(Guid.CreateVersion7()), Now);

    private static Quotation WithoutPlan() =>
        Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0002", Guid.CreateVersion7(), new MemberId(Guid.CreateVersion7()), null, null,
            null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, new MemberId(Guid.CreateVersion7()), Now);

    private static Task<ProjectQuotationBillingOptionsDto> ReadAsync(
        Quotation quotation,
        IProjectQuotationBillingOptions options,
        IExecutionContext? context = null,
        ITenantModules? modules = null,
        Guid? tenantId = null) =>
        new GetProjectBillingOptionsHandler(
                new StubQuotationRepository(quotation), options,
                context ?? new StubExecutionContext(SubjectId, TenantId),
                modules ?? FixedTenantModules.Simulated)
            .HandleAsync(new GetProjectBillingOptionsQuery(tenantId ?? TenantId, quotation.Id.Value), Ct);

    private static void AssertCompanies(
        ProjectQuotationBillingOptionsDto dto, params ProjectQuotationBillingCompanyOption[] expected)
    {
        Assert.Equal(expected.Length, dto.Companies.Count);
        Assert.All(expected.Zip(dto.Companies), pair =>
        {
            Assert.Equal((pair.First.Id, pair.First.Name), (pair.Second.Id, pair.Second.Name));
            Assert.Equal(pair.First.Accounts, pair.Second.Accounts);
        });
    }

    [Fact]
    public async Task WhoManagesProjectsReadsTheOptionsWithoutReadingCompanies()
    {
        var options = new StubBillingOptions(
            Company(Verde, "Verde S.A.S.", Account("010", "USD"), Account("009")),
            Company(Azul, "Azul Ltda."));

        var dto = await ReadAsync(
            Estimating(), options, new StubExecutionContext(SubjectId, TenantId, "companies.company.read"));

        AssertCompanies(
            dto,
            Company(Verde, "Verde S.A.S.", Account("010", "USD"), Account("009")),
            Company(Azul, "Azul Ltda."));
    }

    [Fact]
    public async Task WithoutManageOrInAnotherTenantIsForbiddenBeforeAnything()
    {
        // Una cotización sin plan sería 404: el 403 tiene que ganar.
        var quotation = WithoutPlan();
        var options = new StubBillingOptions(Company(Azul, "Azul Ltda."));

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() => ReadAsync(
            quotation, options, new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage)));
        var foreign = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ReadAsync(quotation, options, tenantId: Guid.CreateVersion7()));

        Assert.Equal(("authorization.denied", "authorization.denied"), (denied.Code, foreign.Code));
    }

    [Fact]
    public async Task WithTheModuleOffIsModuleNotEnabled()
    {
        var modules = new FixedTenantModules(
            TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Projects])));

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ReadAsync(Estimating(), new StubBillingOptions(), modules: modules));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
    }

    [Fact]
    public async Task AQuotationWithoutAPlanIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => ReadAsync(WithoutPlan(), new StubBillingOptions()));

        Assert.Equal("quotation.quotation.not_found", error.Code);
    }

    [Fact]
    public async Task TheOptionsAreServedInEveryStage()
    {
        var options = new StubBillingOptions(Company(Azul, "Azul Ltda."));

        Quotation[] quotations =
        [
            Estimating(),
            new ProjectPricingFixtures().UnpricedQuotation(),
            ProjectClientResponseTests.Ready(),
        ];
        // Una etapa nueva sin su cotización hace fallar la prueba.
        Assert.Equal(
            Enum.GetValues<ProjectQuotationStage>(), quotations.Select(quotation => quotation.ProjectStage!.Value));

        foreach (var quotation in quotations)
        {
            AssertCompanies(await ReadAsync(quotation, options), Company(Azul, "Azul Ltda."));
        }
    }

    [Fact]
    public async Task AnAccountInAnUnsupportedCurrencyIsNotOffered()
    {
        var options = new StubBillingOptions(
            Company(Azul, "Azul Ltda.", Account("009"), Account("010", "ZZZ")),
            Company(Verde, "Verde S.A.S.", Account("011", "ZZZ")));

        var dto = await ReadAsync(Estimating(), options);

        AssertCompanies(dto, Company(Azul, "Azul Ltda.", Account("009")), Company(Verde, "Verde S.A.S."));
    }
}
