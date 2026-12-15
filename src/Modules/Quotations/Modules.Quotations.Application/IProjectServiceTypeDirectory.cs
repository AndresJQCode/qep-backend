namespace Modules.Quotations.Application;

/// <summary>Un tipo de servicio de la configuración de Proyectos tal como lo necesita el precio de una cotización: su nombre, la
/// variante del catálogo que se factura, si es el de por defecto y si está archivado.</summary>
public sealed record ProjectServiceTypeFacts(Guid Id, string Name, Guid VariantId, bool IsDefault, bool Archived);

/// <summary>
/// Puerto hacia el módulo Projects (spec 2026-12-15 de precio, §2): los tipos de servicio con que se factura cada ítem. Declarado acá
/// y no como referencia a <c>Modules.Projects.Application</c>: ningún módulo de negocio referencia a otro
/// (<c>QuotationsLayerTests</c>), y el adaptador vive en Bootstrapper, que sí ve los dos. El IVA, si la variante está activa y si es un
/// servicio no salen de acá sino del catálogo (<see cref="IQuotationProductPricingLookup"/>): una sola fuente para la tasa.
/// </summary>
public interface IProjectServiceTypeDirectory
{
    /// <summary>Todos los tipos del tenant, archivados incluidos. Uno de otro tenant no aparece.</summary>
    Task<IReadOnlyList<ProjectServiceTypeFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
