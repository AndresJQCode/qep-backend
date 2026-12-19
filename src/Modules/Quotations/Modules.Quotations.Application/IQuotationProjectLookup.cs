namespace Modules.Quotations.Application;

/// <summary>Puerto hacia Projects (tarjeta 575, D-3): el proyecto que nació de una cotización, si nació. Declarado acá y no como
/// referencia a <c>Modules.Projects.Application</c>: ningún módulo de negocio referencia a otro (<c>QuotationsLayerTests</c>), y el
/// adaptador vive en Bootstrapper.</summary>
public interface IQuotationProjectLookup
{
    /// <summary>El id del proyecto de la cotización en el tenant, o null si no tiene. Uno de otro tenant no aparece.</summary>
    Task<Guid?> FindProjectIdAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
}
