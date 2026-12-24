using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Carga la cotización con plan de las rutas nuevas. Una que no existe en el tenant, o que existe pero no es de plan
/// (estándar o de proyecto de noviembre), es <c>404 quotation.quotation.not_found</c> (D-15): las rutas de Proyectos no atienden
/// a las de noviembre, y el 404 no distingue un caso de otro.</summary>
internal static class ProjectQuotationLoader
{
    public static async Task<Quotation> LoadAsync(
        IQuotationRepository repository, Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var quotation = await repository.FindAsync(tenantId, new QuotationId(quotationId), cancellationToken);
        return quotation is { HasProjectPlan: true } ? quotation : throw QuotationNotFound.For(quotationId);
    }

    /// <summary>Lo mismo sin rastreo, para un cálculo previo que muta el agregado en memoria y no puede dejar nada en el change tracker
    /// (como <c>PreviewQuotationHandler</c>).</summary>
    public static async Task<Quotation> LoadUntrackedAsync(
        IQuotationRepository repository, Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var quotation = await repository.FindUntrackedAsync(tenantId, new QuotationId(quotationId), cancellationToken);
        return quotation is { HasProjectPlan: true } ? quotation : throw QuotationNotFound.For(quotationId);
    }
}
