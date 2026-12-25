using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Lo que el barrido del seguimiento lee y marca (spec 796), sólo sobre tablas de Quotations. Un envío admite un aviso mientras su
/// enlace sea de seguimiento, sin revocar ni aprobar, la cotización siga enviada y el cliente no haya pedido cambios ni rechazado
/// desde ese envío; lo último se mira en el historial, porque editar la cabecera borra la respuesta de la cotización. La marca es
/// una sola sentencia condicional: con dos réplicas gana una sola. Todo método filtra por <c>tenant_id</c>, salvo
/// <see cref="ListTenantIdsAsync"/>.
/// </summary>
internal sealed class ProjectQuotationFollowUpStore(QuotationsDbContext dbContext) : IProjectQuotationFollowUpStore
{
    // Las mismas condiciones de Followable(), dentro de la sentencia que marca: una réplica que espera la fila las vuelve a evaluar.
    private const string StillWaiting = $$"""
        link.follow_up AND link.revoked_at IS NULL AND link.approved_at IS NULL
          AND EXISTS (
              SELECT 1 FROM quotations.quotations AS quotation
              WHERE quotation.id = link.quotation_id AND quotation.tenant_id = link.tenant_id
                AND quotation.status = '{{nameof(QuotationStatus.Sent)}}' AND quotation.deleted_at IS NULL)
          AND NOT EXISTS (
              SELECT 1 FROM quotations.quotation_history AS history
              WHERE history.quotation_id = link.quotation_id AND history.event_at >= link.created_at
                AND history.event_type IN (
                    '{{nameof(QuotationHistoryEventType.ClientChangesRequested)}}',
                    '{{nameof(QuotationHistoryEventType.ClientRejected)}}'))
        """;

    private const string MarkAwaitingReply = $$"""
        UPDATE quotations.project_approval_links AS link
        SET awaiting_reply_notified_at = {0}
        WHERE link.tenant_id = {1} AND link.id = {2} AND link.awaiting_reply_notified_at IS NULL
          AND {{StillWaiting}}
        """;

    private const string MarkExpiring = $$"""
        UPDATE quotations.project_approval_links AS link
        SET expiring_notified_at = {0}
        WHERE link.tenant_id = {1} AND link.id = {2} AND link.expiring_notified_at IS NULL
          AND {{StillWaiting}}
        """;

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
        var sql = due.Notice == ProjectFollowUpNotice.AwaitingReply ? MarkAwaitingReply : MarkExpiring;
        return await dbContext.Database.ExecuteSqlRawAsync(
            sql, [now.ToUniversalTime(), due.TenantId, due.LinkId], cancellationToken) == 1;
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
