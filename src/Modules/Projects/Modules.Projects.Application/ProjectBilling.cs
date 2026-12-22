using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectBillingQuery(Guid TenantId, Guid Id) : IQuery<ProjectBillingDto>;

/// <summary>
/// El plan de cobro de un proyecto (spec 2026-12-22, tarjeta 631). Pide <c>projects.billing.manage</c>, no <c>projects.manage</c>: es
/// dinero. Un proyecto en blanco se cobra por lo ejecutado y no tiene hitos. Uno nacido de una cotización lee sus hitos y su soporte
/// congelados por <see cref="IProjectsBillingPlanSource"/>; no los recalcula.
/// </summary>
public sealed class GetProjectBillingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectsBillingPlanSource plans,
    ITenantDefaultCurrency defaultCurrency,
    ITenantClock clock)
    : IQueryHandler<GetProjectBillingQuery, ProjectBillingDto>
{
    public async Task<ProjectBillingDto> HandleAsync(GetProjectBillingQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);

        if (project.QuotationId is not null)
        {
            _ = await plans.FindAsync(query.TenantId, project.QuotationId.Value, cancellationToken);
            throw new InvalidOperationException("Pending: the billing plan of a project with a quotation.");
        }

        var currency = await defaultCurrency.GetAsync(query.TenantId, cancellationToken);
        var calendar = await clock.GetAsync(query.TenantId, cancellationToken);
        return new ProjectBillingDto(
            ProjectBillingMode.Executed.ToString(),
            currency,
            null,
            BillingCut.NextOn(calendar.Today),
            [],
            null,
            [],
            new ProjectBillingTotalsDto(null, 0m, 0m, 0m),
            [],
            0);
    }
}
