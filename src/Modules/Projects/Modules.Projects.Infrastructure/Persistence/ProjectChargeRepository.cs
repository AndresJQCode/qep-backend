using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectChargeRepository(ProjectsDbContext dbContext) : IProjectChargeRepository
{
    // Con seguimiento: anular un cobro trabaja sobre lo que lee. La búsqueda va por tenant, proyecto e id: un cobro de otro proyecto es
    // «no encontrado». Con sus prefacturas (tarjeta 658): anular o facturar sin verlas dejaría una vigente.
    public Task<ProjectCharge?> FindAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .Include(charge => charge.PreInvoices)
            .FirstOrDefaultAsync(
                charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Id == chargeId, cancellationToken);

    public Task<ProjectCharge?> FindUntrackedAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .AsNoTracking()
            .Include(charge => charge.PreInvoices)
            .FirstOrDefaultAsync(
                charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Id == chargeId, cancellationToken);

    public Task<ProjectCharge?> FindByPreInvoiceAsync(Guid tenantId, Guid preInvoiceId, CancellationToken cancellationToken) =>
        dbContext.Charges
            .Include(charge => charge.PreInvoices)
            .FirstOrDefaultAsync(
                charge => charge.TenantId == tenantId && charge.PreInvoices.Any(preInvoice => preInvoice.Id == preInvoiceId),
                cancellationToken);

    public async Task<IReadOnlyList<ProjectCharge>> ListMissingPreInvoiceAccountAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .Include(charge => charge.PreInvoices)
            .Where(charge => charge.TenantId == tenantId
                && charge.ProjectId == projectId
                && charge.Status == ProjectChargeStatus.Confirmed
                && charge.PreInvoices.Any(preInvoice =>
                    preInvoice.Status == ProjectPreInvoiceStatus.Generated && preInvoice.BankName == null))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectCharge>> ListByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .AsNoTracking()
            .Include(charge => charge.PreInvoices)
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId)
            .OrderByDescending(charge => charge.Number)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectCharge>> ListByProjectForUpdateAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .Include(charge => charge.PreInvoices)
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

    // Una consulta: los cobros de esos hitos, y en memoria el de número mayor de cada uno (son pocos por proyecto).
    public async Task<IReadOnlyDictionary<Guid, ProjectCharge>> ListLatestOfMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken)
    {
        var charges = await dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId
                && charge.ProjectId == projectId
                && charge.MilestoneId != null
                && milestoneIds.Contains(charge.MilestoneId.Value))
            .ToListAsync(cancellationToken);
        return charges
            .GroupBy(charge => charge.MilestoneId!.Value)
            .ToDictionary(group => group.Key, group => group.MaxBy(charge => charge.Number)!);
    }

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

    public async Task<IReadOnlySet<Guid>> ListLiveMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken) =>
        await dbContext.Charges
            .AsNoTracking()
            .Where(charge => charge.TenantId == tenantId
                && charge.ProjectId == projectId
                && charge.Status != ProjectChargeStatus.Voided
                && charge.MilestoneId != null
                && milestoneIds.Contains(charge.MilestoneId.Value))
            .Select(charge => charge.MilestoneId!.Value)
            .ToHashSetAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectChargeLine>> ListLinesAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        await dbContext.ChargeLines
            .AsNoTracking()
            .Where(line => line.TenantId == tenantId && line.ChargeId == chargeId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BilledStory>> ListBilledByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var billed = TimeEntryBilling.BilledStatuses;
        return await dbContext.ChargeLines
            .AsNoTracking()
            .Where(line => line.TenantId == tenantId
                && dbContext.Charges.Any(charge => charge.Id == line.ChargeId
                    && charge.TenantId == tenantId
                    && charge.ProjectId == projectId
                    && billed.Contains(charge.Status)))
            .GroupBy(line => line.StoryId)
            .Select(group => new BilledStory(group.Key, group.Sum(line => line.Value)))
            .ToListAsync(cancellationToken);
    }

    public void Add(ProjectCharge charge) => dbContext.Charges.Add(charge);

    public void AddLines(IReadOnlyList<ProjectChargeLine> lines) => dbContext.ChargeLines.AddRange(lines);

    public void Remove(ProjectCharge charge) => dbContext.Charges.Remove(charge);
}
