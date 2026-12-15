namespace Modules.Companies.Application;

/// <summary>
/// Si alguna fila sin llave foránea de otro módulo nombra una compañía (spec 2026-12-11): una cotización o un pedido que la cobra, una
/// moneda de la tienda, un distribuidor, una tienda de Shopify, la configuración de Siigo, un concepto de nómina, un concepto
/// recurrente o la cuenta de cobro de un agente. Con alguna no se borra, porque quedaría apuntando a nada. Companies no referencia
/// a esos módulos (<c>CompaniesLayerTests</c>): lo implementa un adaptador del Bootstrapper. Las tablas que sí tienen llave foránea
/// las frena PostgreSQL y <c>CompaniesUnitOfWork</c> traduce esa violación.
/// </summary>
public interface ICompanyUsage
{
    /// <summary>
    /// Si alguna de esas filas del mismo tenant nombra la compañía, en cualquier estado. Una fila de otro tenant no cuenta.
    /// </summary>
    Task<bool> IsUsedAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}
