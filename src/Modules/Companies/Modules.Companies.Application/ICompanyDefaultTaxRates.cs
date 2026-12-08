namespace Modules.Companies.Application;

/// <summary>
/// Las tasas de IVA por defecto de un país (spec 2026-11-17 §5.3, R6; por país desde 2026-12-07). Companies no ve Catalog ni
/// Quotations: el adaptador (<c>CompanyDefaultTaxRates</c>) vive en Bootstrapper, que crea las tasas en Catalog y fija la del
/// envío en Quotations.
/// </summary>
public interface ICompanyDefaultTaxRates
{
    /// <summary>
    /// Idempotente. Crea las tasas por defecto del país (<c>TaxCountries</c>) si el tenant no tiene ninguna tasa de IVA
    /// activa de ese país, y fija la del envío con la general si está vacía. Un país sin tasas por defecto no hace nada. Se
    /// llama después de guardar la empresa: un fallo no la deshace.
    /// </summary>
    Task EnsureDefaultVatAsync(Guid tenantId, string country, Guid? actorId, CancellationToken cancellationToken);
}
