namespace Modules.Quotations.Application;

/// <summary>
/// La regla de la tasa de IVA del flete del tenant: la configurada, sólo si existe y está activa. La comparten el envío de los
/// documentos (<see cref="ShippingResolver"/>) y la tienda pública, que la lee por su puerto.
/// </summary>
public static class FreightTaxRates
{
    /// <summary>El porcentaje de la tasa activa, o <c>null</c> sin tasa configurada, borrada o inactiva.</summary>
    public static async Task<int?> FindActivePercentageAsync(
        IQuotationSettingsStore settingsStore,
        IQuotationTaxRateLookup taxRates,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(taxRates);

        var rateId = await settingsStore.GetFreightTaxRateIdAsync(tenantId, cancellationToken);
        var rate = rateId is { } value
            ? await taxRates.FindAsync(tenantId, value, cancellationToken)
            : null;
        return rate is { IsActive: true } ? rate.Percentage : null;
    }
}
