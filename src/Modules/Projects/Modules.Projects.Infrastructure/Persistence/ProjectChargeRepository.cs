using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectChargeRepository(ProjectsDbContext dbContext) : IProjectChargeRepository
{
    // Con seguimiento: anular un cobro trabaja sobre lo que lee. La búsqueda va por tenant, proyecto e id: un cobro de otro proyecto es
    // «no encontrado».
    public Task<ProjectCharge?> FindAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        dbContext.Charges.FirstOrDefaultAsync(
            charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Id == chargeId, cancellationToken);

    public async Task<IReadOnlyList<ProjectCharge>> ListByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId)
            .OrderByDescending(charge => charge.Number)
            .ToListAsync(cancellationToken);

    public Task<ProjectCharge?> FindLatestOfMilestoneAsync(
        Guid tenantId, Guid projectId, Guid milestoneId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.MilestoneId == milestoneId)
            .OrderByDescending(charge => charge.Number)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<ProjectCharge?> FindLatestOfSupportAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Kind == ProjectChargeKind.Support)
            .OrderByDescending(charge => charge.Number)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<ProjectCharge?> FindOpenDraftAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .AsNoTracking()
            .FirstOrDefaultAsync(
                charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Status == ProjectChargeStatus.Draft,
                cancellationToken);

    public async Task<IReadOnlyList<ProjectPaidMilestone>> ListPaidMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId
                && projectIds.Contains(charge.ProjectId)
                && charge.Status == ProjectChargeStatus.Paid
                && charge.MilestoneId != null)
            .Select(charge => new ProjectPaidMilestone(charge.ProjectId, charge.MilestoneId!.Value))
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectTouchedMilestone>> ListTouchedMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId
                && projectIds.Contains(charge.ProjectId)
                && charge.MilestoneId != null)
            .Select(charge => new ProjectTouchedMilestone(charge.ProjectId, charge.MilestoneId!.Value))
            .Distinct()
            .ToListAsync(cancellationToken);

    public void Add(ProjectCharge charge) => dbContext.Charges.Add(charge);
}
