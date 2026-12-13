using Modules.Quotations.Application;
using Modules.Store.Application;

namespace Bootstrapper;

/// <summary>Quotations → Store: la tasa de IVA del flete del tenant, con la misma regla con que los documentos la leen.</summary>
internal sealed class StoreFreightTaxRate(IQuotationSettingsStore settings, IQuotationTaxRateLookup taxRates)
    : IStoreFreightTaxRate
{
    public Task<int?> FindActivePercentageAsync(Guid tenantId, CancellationToken cancellationToken) =>
        FreightTaxRates.FindActivePercentageAsync(settings, taxRates, tenantId, cancellationToken);
}
