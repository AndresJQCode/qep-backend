using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Los comentarios del hilo de una cotización de proyecto con plan (spec 2026-12-15 §2). Todo método recibe el tenant: el aislamiento
/// no depende de que quien llama haya cargado antes la cotización. Sólo inserta y lee; guardar es la unidad de trabajo del módulo.
/// </summary>
public interface IProjectQuotationCommentRepository
{
    /// <summary>Los comentarios de la cotización con sus archivos, del más nuevo al más viejo (a igual hora, el id más alto primero).</summary>
    Task<IReadOnlyList<ProjectQuotationComment>> ListAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    /// <summary>Si algún comentario de esta cotización nombra ese archivo: lo único que autoriza a descargarlo.</summary>
    Task<bool> HasFileAsync(Guid tenantId, QuotationId quotationId, Guid fileId, CancellationToken cancellationToken);

    void Add(ProjectQuotationComment comment);
}
