using BuildingBlocks.Application;
using Modules.Reporting.Application;

namespace Modules.Reporting.UnitTests;

/// <summary>
/// Tarjeta 518: sin <see cref="ReportingPermissions.ProjectManage"/> el informe de cotizaciones deja fuera las de proyecto con
/// plan, en el listado y en las dos ventanas del resumen. Todos los contextos llevan
/// <see cref="ReportingPermissions.AllAdvisorsRead"/> para aislar este alcance del de asesor.
/// </summary>
public sealed class ProjectPlanScopeHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");

    [Fact]
    public async Task QuotationsListingWithoutProjectsManageLeavesOutPlanQuotations()
    {
        var source = new FakeQuotationsReportSource();
        var handler = List(source, ReportingPermissions.QuotationRead, ReportingPermissions.AllAdvisorsRead);

        await handler.HandleAsync(new ListQuotationsReportQuery(Filter(), 1, 50), TestContext.Current.CancellationToken);

        Assert.False(source.LastCriteria!.IncludeProjectPlans);
    }

    [Fact]
    public async Task QuotationsListingWithProjectsManageIncludesPlanQuotations()
    {
        var source = new FakeQuotationsReportSource();
        var handler = List(
            source,
            ReportingPermissions.QuotationRead,
            ReportingPermissions.AllAdvisorsRead,
            ReportingPermissions.ProjectManage);

        await handler.HandleAsync(new ListQuotationsReportQuery(Filter(), 1, 50), TestContext.Current.CancellationToken);

        Assert.True(source.LastCriteria!.IncludeProjectPlans);
    }

    [Fact]
    public async Task QuotationsSummaryWithoutProjectsManageLeavesThemOutOfTheRangeAndThePrecedingWindow()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Summary(source, ReportingPermissions.QuotationRead, ReportingPermissions.AllAdvisorsRead);

        await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(Filter(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31))),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, source.SummarizedCriteria.Count);
        Assert.All(source.SummarizedCriteria, criteria => Assert.False(criteria.IncludeProjectPlans));
    }

    [Fact]
    public async Task QuotationsSummaryWithProjectsManageIncludesThemInBothWindows()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Summary(
            source,
            ReportingPermissions.QuotationRead,
            ReportingPermissions.AllAdvisorsRead,
            ReportingPermissions.ProjectManage);

        await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(Filter(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31))),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, source.SummarizedCriteria.Count);
        Assert.All(source.SummarizedCriteria, criteria => Assert.True(criteria.IncludeProjectPlans));
    }

    /// <summary>El permiso nuevo no es de entrada: sin reporting.quotation.read no se abre el informe.</summary>
    [Fact]
    public async Task ProjectsManageAloneDoesNotOpenTheReport()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Summary(source, ReportingPermissions.ProjectManage);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            handler.HandleAsync(
                new GetQuotationsReportSummaryQuery(Filter()), TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(source.SummarizedCriteria);
    }

    private static ListQuotationsReportHandler List(IQuotationsReportSource source, params string[] permissions) =>
        new(
            source,
            new QuotationsReportFilterValidator(),
            new FakeExecutionContext(Tenant, permissions),
            new FixedTenantClock(),
            new FakeMembershipDirectory());

    private static GetQuotationsReportSummaryHandler Summary(IQuotationsReportSource source, params string[] permissions) =>
        new(
            source,
            new QuotationsReportFilterValidator(),
            new FakeExecutionContext(Tenant, permissions),
            new FixedTenantClock(),
            new FakeMembershipDirectory());

    private static QuotationsReportFilter Filter(DateOnly? from = null, DateOnly? to = null) =>
        new(Tenant, from, to, AdvisorId: null, ClientId: null, Status: null);
}
