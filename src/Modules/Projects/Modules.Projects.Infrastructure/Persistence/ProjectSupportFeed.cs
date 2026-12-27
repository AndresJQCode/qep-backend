using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Los cierres que el aviso del plazo de soporte mira (tarjeta 806). El cierre vigente es la fila <c>Closed</c> más reciente del historial
/// (<c>occurred_at</c>, después <c>id</c>), y sólo cuenta si el proyecto sigue cerrado. Sin seguimiento. Todos los métodos filtran por empresa,
/// salvo <see cref="ListTenantIdsAsync"/>, que sólo devuelve ids de empresa.
/// </summary>
internal sealed class ProjectSupportFeed(ProjectsDbContext dbContext) : IProjectSupportFeed
{
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.Projects.AsNoTracking()
            .Where(project => project.QuotationId != null && project.ClosedOn != null)
            .Select(project => project.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectSupportProject>> ListProjectsAsync(
        Guid tenantId, DateOnly today, Guid? afterProjectId, int take, CancellationToken cancellationToken)
    {
        var closings = Closings(tenantId);
        // La marca y la ventana del aviso (tarjeta 848) se filtran antes de paginar: filtrar la página ya cortada dejaría páginas cortas y el
        // barrido creería que terminó. Sin ventana guardada el cierre sale, y el barrido la guarda al leer su plan.
        return await dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.QuotationId != null && project.ClosedOn != null
                && closings.Any(change => change.ProjectId == project.Id)
                && !dbContext.SupportNoticeMarks.Any(mark => mark.TenantId == tenantId
                    && mark.ClosingId == closings.Where(change => change.ProjectId == project.Id).Select(change => change.Id).FirstOrDefault())
                && !dbContext.SupportNoticeWindows.Any(window => window.TenantId == tenantId
                    && window.ClosingId == closings.Where(change => change.ProjectId == project.Id).Select(change => change.Id).FirstOrDefault()
                    && (window.NotifyFrom == null || today < window.NotifyFrom || window.NotifyUntil < today)))
            .PageAfter(afterProjectId, take)
            .Select(project => new ProjectSupportProject(
                project.Id,
                project.Name,
                project.ResponsibleMemberId,
                project.QuotationId!.Value,
                project.Status,
                project.ClosedOn,
                closings.Where(change => change.ProjectId == project.Id).Select(change => change.Id).FirstOrDefault()))
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid?> FindClosingIdAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var closings = Closings(tenantId);
        return await dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.Id == projectId && project.ClosedOn != null)
            .Select(project => closings.Where(change => change.ProjectId == project.Id).Select(change => (Guid?)change.Id).FirstOrDefault())
            .FirstOrDefaultAsync(cancellationToken);
    }

    // Los cierres de la empresa, el más reciente primero. Se compone dentro de cada consulta: todo se filtra en SQL.
    private IQueryable<ProjectStatusChange> Closings(Guid tenantId) =>
        dbContext.StatusChanges.AsNoTracking()
            .Where(change => change.TenantId == tenantId && change.Status == ProjectStatus.Closed)
            .OrderByDescending(change => change.OccurredAt)
            .ThenByDescending(change => change.Id);
}
