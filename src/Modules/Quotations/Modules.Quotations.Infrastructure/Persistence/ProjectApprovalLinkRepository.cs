using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Los enlaces de aprobación sobre el <see cref="QuotationsDbContext"/> (spec 2026-12-15 de envío). Todo método filtra por
/// <c>tenant_id</c>. La búsqueda es por el hash del token en la base: el token nunca se compara en memoria. <see cref="Add"/> sólo
/// marca el enlace: lo escribe la unidad de trabajo del módulo, en la misma transacción que la cotización.
/// </summary>
internal sealed class ProjectApprovalLinkRepository(QuotationsDbContext dbContext) : IProjectApprovalLinkRepository
{
    public async Task<ProjectApprovalLink?> FindByTokenHashAsync(
        Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
        await dbContext.ProjectApprovalLinks
            .FirstOrDefaultAsync(link => link.TenantId == tenantId && link.TokenHash == tokenHash, cancellationToken);

    public async Task<ProjectApprovalLink?> FindUntrackedByTokenHashAsync(
        Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
        await dbContext.ProjectApprovalLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(link => link.TenantId == tenantId && link.TokenHash == tokenHash, cancellationToken);

    public async Task<IReadOnlyList<ProjectApprovalLink>> ListUnrevokedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        await dbContext.ProjectApprovalLinks
            .Where(link => link.TenantId == tenantId && link.QuotationId == quotationId && link.RevokedAt == null)
            .OrderBy(link => link.CreatedAt)
            .ToListAsync(cancellationToken);

    public void Add(ProjectApprovalLink link) => dbContext.ProjectApprovalLinks.Add(link);

    public async Task RevokeAsync(Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.ProjectApprovalLinks
            .Where(link => link.TenantId == tenantId && link.Id == linkId && link.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(link => link.RevokedAt, now), cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> ListViewsAsync(
        Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken)
    {
        var ids = quotationIds.ToArray();
        var links = await dbContext.ProjectApprovalLinks
            .AsNoTracking()
            .Where(link => link.TenantId == tenantId && ids.Contains(link.QuotationId) && link.RevokedAt == null)
            .Select(link => new { link.QuotationId, link.CreatedAt, link.FirstViewedAt, link.LastViewedAt })
            .ToListAsync(cancellationToken);

        // Reenviar revoca los anteriores, así que casi siempre hay uno; si hubiera más, gana el último envío.
        return links
            .GroupBy(link => link.QuotationId.Value)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var latest = group.MaxBy(link => link.CreatedAt)!;
                    return new ProjectQuotationViews(latest.FirstViewedAt, latest.LastViewedAt);
                });
    }

    public async Task RecordViewAsync(
        Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken)
    {
        // La misma condición limita las escrituras y evita que una petición atrasada devuelva la última apertura.
        var stale = viewedAt - ProjectApprovalLink.ViewPrecision;
        await dbContext.ProjectApprovalLinks
            .Where(link => link.TenantId == tenantId && link.Id == linkId && link.RevokedAt == null && link.ApprovedAt == null
                && (link.LastViewedAt == null || link.LastViewedAt <= stale))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(link => link.FirstViewedAt, link => link.FirstViewedAt ?? viewedAt)
                    .SetProperty(link => link.LastViewedAt, viewedAt),
                cancellationToken);
    }
}
