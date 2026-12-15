using Bootstrapper.Copilot;
using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Modules.Ai.Application;
using Modules.Authorization.Application;
using Modules.Reporting.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 518: las dos herramientas del copiloto del informe de cotizaciones obedecen la misma regla que el endpoint. Van por el
/// ejecutor y los handlers reales: el alcance de las de proyecto lo decide el handler con los permisos del miembro, no la herramienta.
/// </summary>
public sealed class CopilotQuotationsReportScopeTests
{
    private const string SummaryTool = "get_quotations_summary";
    private const string ListTool = "list_quotations_report";
    private const string Range = """{"from":"2026-01-01","to":"2026-01-31"}""";

    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly CopilotPrincipal Principal = new(Tenant, Member);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly RecordingSource _source = new();

    [Fact]
    public async Task TheCopilotQuotationsListLeavesOutPlanQuotationsWithoutProjectsManage()
    {
        var result = await RunAsync(ListTool, "{}", ReportingPermissions.QuotationRead, ReportingPermissions.AllAdvisorsRead);

        Assert.False(result.IsError);
        Assert.False(Assert.Single(_source.Criteria).IncludeProjectPlans);
    }

    [Fact]
    public async Task TheCopilotQuotationsSummaryLeavesOutPlanQuotationsWithoutProjectsManage()
    {
        var result = await RunAsync(SummaryTool, Range, ReportingPermissions.QuotationRead, ReportingPermissions.AllAdvisorsRead);

        Assert.False(result.IsError);
        Assert.Equal(2, _source.Criteria.Count);
        Assert.All(_source.Criteria, criteria => Assert.False(criteria.IncludeProjectPlans));
    }

    [Theory]
    [InlineData(SummaryTool)]
    [InlineData(ListTool)]
    public async Task TheCopilotQuotationsToolsIncludePlanQuotationsWithProjectsManage(string tool)
    {
        var result = await RunAsync(
            tool,
            Range,
            ReportingPermissions.QuotationRead,
            ReportingPermissions.AllAdvisorsRead,
            ReportingPermissions.ProjectManage);

        Assert.False(result.IsError);
        Assert.NotEmpty(_source.Criteria);
        Assert.All(_source.Criteria, criteria => Assert.True(criteria.IncludeProjectPlans));
    }

    private async Task<CopilotToolResult> RunAsync(string tool, string arguments, params string[] permissions)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuthorizationService>(new FixedPermissions(permissions));
        services.AddSingleton<ITenantModules, AllModules>();
        services.AddHttpContextAccessor();
        services.AddQepExecutionContext();
        services.AddScoped<IRequestDispatcher, Bootstrapper.Messaging.RequestDispatcher>();
        services.AddSingleton<IQuotationsReportSource>(_source);
        services.AddSingleton<ITenantClock, FixedClock>();
        services.AddSingleton<IMembershipDirectory, ActiveMembership>();
        services.AddSingleton<IValidator<QuotationsReportFilter>, QuotationsReportFilterValidator>();
        services.AddScoped<IQueryHandler<ListQuotationsReportQuery, ReportPage<QuotationsReportItemDto>>, ListQuotationsReportHandler>();
        services.AddScoped<IQueryHandler<GetQuotationsReportSummaryQuery, QuotationsReportSummaryDto>, GetQuotationsReportSummaryHandler>();
        using var provider = services.BuildServiceProvider();

        var executor = new CopilotToolExecutor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            CopilotReportTools.All().Where(candidate => candidate.Contract.Name is SummaryTool or ListTool));
        return await executor.ExecuteAsync(Principal, tool, arguments, Ct);
    }

    private sealed class RecordingSource : IQuotationsReportSource
    {
        public List<QuotationsReportCriteria> Criteria { get; } = [];

        public Task<(IReadOnlyList<QuotationsReportItemDto> Items, int Total)> ListAsync(
            QuotationsReportCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            Criteria.Add(criteria);
            return Task.FromResult(((IReadOnlyList<QuotationsReportItemDto>)[], 0));
        }

        public Task<QuotationsReportAggregate> SummarizeAsync(
            QuotationsReportCriteria criteria, QuotationsSummaryOptions options, CancellationToken cancellationToken)
        {
            Criteria.Add(criteria);
            return Task.FromResult(new QuotationsReportAggregate(
                0, [], [], [], [], [], [], [], [],
                new QuotationValidityDto(
                    new ReportBucketDto(0, []), new ReportBucketDto(0, []), new ReportBucketDto(0, []), new ReportBucketDto(0, []), 0),
                []));
        }
    }

    private sealed class FixedPermissions(IReadOnlyCollection<string> permissions) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(Guid subjectId, Guid tenantId, string permission, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(Guid subjectId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>?>(permissions);
    }

    private sealed class AllModules : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(TenantModuleSet.FromStored(TenantModuleKeys.All));
    }

    private sealed class FixedClock : ITenantClock
    {
        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new TenantCalendar(
                new DateTimeOffset(2026, 9, 3, 14, 30, 0, TimeSpan.Zero), TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")));
    }

    private sealed class ActiveMembership : IMembershipDirectory
    {
        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(Member);

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
