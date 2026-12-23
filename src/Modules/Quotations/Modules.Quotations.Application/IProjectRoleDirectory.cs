namespace Modules.Quotations.Application;

/// <summary>Un rol de la configuración de Proyectos tal como lo necesita una cotización: su nombre, sus tarifas por hora (una por moneda,
/// por código de moneda), si está archivado y su lugar en la lista del tenant.</summary>
public sealed record ProjectRoleFacts(
    Guid Id, string Name, IReadOnlyDictionary<string, decimal> Rates, bool Archived, int Position)
{
    /// <summary>La tarifa del rol en <paramref name="currency"/>, o <c>null</c> si no tiene una en esa moneda. Nunca convierte ni usa la de otra
    /// moneda: un número en pesos no es un número en dólares.</summary>
    public decimal? RateIn(string currency) => Rates.TryGetValue(currency, out var rate) ? rate : null;
}

/// <summary>
/// Puerto hacia el módulo Projects (spec 2026-12-15 §2): los roles y las tarifas con que se estima y se sugiere un precio.
/// Declarado acá y no como referencia a <c>Modules.Projects.Application</c>: ningún módulo de negocio referencia a otro
/// (<c>QuotationsLayerTests</c>), y el adaptador vive en Bootstrapper, que sí ve los dos.
/// </summary>
public interface IProjectRoleDirectory
{
    /// <summary>Todos los roles del tenant, archivados incluidos, en el orden de la lista. Uno de otro tenant no aparece.</summary>
    Task<IReadOnlyList<ProjectRoleFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
