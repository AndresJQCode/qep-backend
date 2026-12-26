using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Lo que el barrido del seguimiento lee y marca (spec 796), sólo sobre tablas de Quotations. Un envío admite un aviso mientras su
/// enlace sea de seguimiento, sin revocar ni aprobar, la cotización siga enviada y el cliente no haya pedido cambios ni rechazado
/// desde ese envío; lo último se mira en el historial, porque editar la cabecera borra la respuesta de la cotización. Esas
/// condiciones viven sólo en <see cref="Followable"/>: la lectura y la marca parten de ahí. La marca es una sola sentencia
/// condicional: con dos réplicas gana una sola. Todo método filtra por <c>tenant_id</c>, salvo <see cref="ListTenantIdsAsync"/>.
/// </summary>
internal sealed class ProjectQuotationFollowUpStore(QuotationsDbContext dbContext) : IProjectQuotationFollowUpStore
{
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
        await Followable()
            .Select(link => link.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectFollowUpCandidate>> ListCandidatesAsync(
        Guid tenantId, Guid? afterLinkId, int take, CancellationToken cancellationToken)
    {
        var links = Followable().Where(link => link.TenantId == tenantId);
        if (afterLinkId is { } after)
        {
            // Se traduce a «id > @after» en la base: el mismo orden del orderby de abajo.
            links = links.Where(link => link.Id.CompareTo(after) > 0);
        }

        var rows = await (from link in links
                          join quotation in dbContext.Quotations.AsNoTracking() on link.QuotationId equals quotation.Id
                          where quotation.TenantId == tenantId
                          orderby link.Id
                          select new
                          {
                              link.Id,
                              link.QuotationId,
                              link.CreatedAt,
                              quotation.ValidUntil,
                              link.AwaitingReplyNotifiedAt,
                              link.ExpiringNotifiedAt,
                          })
            .Take(take)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new ProjectFollowUpCandidate(
                row.Id, row.QuotationId.Value, row.CreatedAt, row.ValidUntil,
                row.AwaitingReplyNotifiedAt is null, row.ExpiringNotifiedAt is null))
            .ToList();
    }

    public async Task<bool> TryMarkAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        var markedAt = now.ToUniversalTime();
        // Una sola sentencia UPDATE, con las condiciones sobre la propia fila que marca: una réplica que la espera las vuelve a evaluar.
        var link = Followable().Where(link => link.TenantId == due.TenantId && link.Id == due.LinkId);
        var marked = due.Notice == ProjectFollowUpNotice.AwaitingReply
            ? await link.Where(row => row.AwaitingReplyNotifiedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AwaitingReplyNotifiedAt, markedAt), cancellationToken)
            : await link.Where(row => row.ExpiringNotifiedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ExpiringNotifiedAt, markedAt), cancellationToken);
        return marked == 1;
    }

    /// <summary>Los envíos a los que todavía les falta un aviso y que lo admiten.</summary>
    private IQueryable<ProjectApprovalLink> Followable() =>
        dbContext.ProjectApprovalLinks
            .AsNoTracking()
            .Where(link => link.FollowUp && link.RevokedAt == null && link.ApprovedAt == null
                && (link.AwaitingReplyNotifiedAt == null || link.ExpiringNotifiedAt == null)
                && dbContext.Quotations.Any(quotation => quotation.Id == link.QuotationId && quotation.TenantId == link.TenantId
                    && quotation.Status == QuotationStatus.Sent && quotation.DeletedAt == null)
                && !dbContext.QuotationHistoryEntries.Any(entry => entry.QuotationId == link.QuotationId
                    && entry.EventAt >= link.CreatedAt
                    && (entry.EventType == QuotationHistoryEventType.ClientChangesRequested
                        || entry.EventType == QuotationHistoryEventType.ClientRejected)));
}
