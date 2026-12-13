namespace BuildingBlocks.Infrastructure;

/// <summary>
/// El <see cref="ReferenceLock"/> de una compañía: serializa su borrado contra quien le escribe una referencia sin llave foránea
/// (cotizaciones, pedidos, monedas de la tienda, distribuidores, tiendas de Shopify, configuración de Siigo y conceptos de
/// nómina). El orden obligatorio y el nivel de aislamiento están en <see cref="ReferenceLock"/>. La consulta de existencia lee
/// <c>companies.companies</c> por nombre.
/// </summary>
public static class CompanyReferenceLock
{
    public static readonly ReferenceLock Protocol = new(
        "company",
        "companies.company-reference",
        (tenantId, companyId) =>
            $"SELECT EXISTS (SELECT 1 FROM companies.companies WHERE tenant_id = {tenantId} AND id = {companyId}) AS \"Value\"");
}
