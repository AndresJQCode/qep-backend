using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Los comentarios de una cotización de proyecto con plan sobre el <see cref="QuotationsDbContext"/> (spec 2026-12-15 §2). Todo
/// método filtra por <c>tenant_id</c> además de la cotización. <see cref="Add"/> sólo marca el comentario: lo escribe la unidad de
/// trabajo del módulo, en la misma transacción que la auditoría.
/// </summary>
internal sealed class ProjectQuotationCommentRepository(QuotationsDbContext dbContext) : IProjectQuotationCommentRepository
{
    public async Task<IReadOnlyList<ProjectQuotationComment>> ListAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
        await dbContext.ProjectQuotationComments
            .AsNoTracking()
            .Include(comment => comment.Files)
            .Where(comment => comment.TenantId == tenantId && comment.QuotationId == quotationId)
            .OrderByDescending(comment => comment.CreatedAt)
            .ThenByDescending(comment => comment.Id)
            .ToListAsync(cancellationToken);

    public async Task<bool> HasFileAsync(
        Guid tenantId, QuotationId quotationId, Guid fileId, CancellationToken cancellationToken) =>
        await dbContext.ProjectQuotationComments
            .AsNoTracking()
            .AnyAsync(
                comment => comment.TenantId == tenantId
                    && comment.QuotationId == quotationId
                    && comment.Files.Any(file => file.FileId == fileId),
                cancellationToken);

    public void Add(ProjectQuotationComment comment) => dbContext.ProjectQuotationComments.Add(comment);
}
