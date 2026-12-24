namespace Modules.Quotations.Domain;

/// <summary>
/// Las retenciones que aplican a unas bases que no son las de una cotización ni las de un pedido (spec 2026-12-23, tarjeta 676: un cobro de
/// proyecto). Es la misma regla de <c>WithholdingCandidates</c> y <see cref="WithholdingBases"/>, expuesta; aquí no hay otra cuenta.
/// </summary>
public static class ExternalWithholdings
{
    /// <summary>Las de <paramref name="source"/> que aplican, con su base y su monto. La base mínima se mira sobre estas bases, con la unidad
    /// tributaria que <paramref name="taxUnits"/> da para su país (la de la foto si <paramref name="taxUnits"/> es <c>null</c>).</summary>
    public static IReadOnlyList<WithholdingVerdict> Applied(
        IEnumerable<WithholdingRate> source,
        IReadOnlyDictionary<string, TaxUnitPhoto>? taxUnits,
        bool billsToFinalConsumer,
        QuotationBillingAccount? billingAccount,
        string currency,
        Guid? operationCityId,
        WithholdingBases bases)
    {
        ArgumentNullException.ThrowIfNull(source);
        var current = taxUnits is null ? source : source.Select(rate => AtTaxUnit(rate, taxUnits));
        return
        [
            .. WithholdingCandidates
                .Explain(current, billsToFinalConsumer, billingAccount, currency, operationCityId, bases)
                .Where(verdict => verdict.Applies),
        ];
    }

    // Como en un documento editable: sin valor cargado para su país, una base en unidades deja la tasa sin aplicar.
    private static WithholdingRate AtTaxUnit(WithholdingRate rate, IReadOnlyDictionary<string, TaxUnitPhoto> byCountry)
    {
        if (!rate.DependsOnTaxUnit)
        {
            return rate;
        }

        TaxUnitPhoto? unit = byCountry.TryGetValue(rate.Country, out var found) ? found : null;
        return rate with { TaxUnitValue = unit?.Value, TaxUnitYear = unit?.Year };
    }
}
