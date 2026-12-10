using BuildingBlocks.Application;
using BuildingBlocks.Domain.Taxes;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

public sealed record GetTaxRateOptionsQuery(Guid TenantId) : IQuery<TaxRateOptionsDto>;

public sealed class GetTaxRateOptionsHandler(
    ITaxRateCountrySource countrySource,
    ITaxUnitValueRepository taxUnitValues,
    ITenantClock tenantClock,
    IExecutionContext executionContext)
    : IQueryHandler<GetTaxRateOptionsQuery, TaxRateOptionsDto>
{
    public async Task<TaxRateOptionsDto> HandleAsync(
        GetTaxRateOptionsQuery query,
        CancellationToken cancellationToken)
    {
        CatalogAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, CatalogPermissions.TaxRateRead);

        var companyCountries = await countrySource.ListCompanyCountriesAsync(query.TenantId, cancellationToken);

        // El orden es el de TaxCountries.All, no el de las empresas: la lista no cambia según cuál se creó primero.
        var offered = TaxCountries.All
            .Where(country => companyCountries.Contains(country.Country))
            .ToArray();
        var unitValues = await TaxUnitValuesAsync(query.TenantId, offered, cancellationToken);

        var countries = offered
            .Select(country => new TaxRateCountryOptionDto(
                country.Country,
                country.TaxUnitName,
                country.TaxCurrency,
                country.Types
                    .Select(type => new TaxRateTypeOptionDto(
                        type.Type,
                        type.Behavior.ToString(),
                        type.AllowsFraction,
                        type.AllowsMinimumBase,
                        type.Scope.ToString()))
                    .ToArray(),
                unitValues.GetValueOrDefault(country.Country)))
            .ToArray();

        return new TaxRateOptionsDto(countries);
    }

    // El valor vigente de cada país ofrecido que tiene unidad. Los valores y el calendario se leen sólo si hacen falta: sin
    // unidad o sin ningún valor no hay año que elegir.
    private async Task<IReadOnlyDictionary<string, TaxRateTaxUnitValueDto>> TaxUnitValuesAsync(
        Guid tenantId,
        IReadOnlyCollection<TaxCountryDefinition> offered,
        CancellationToken cancellationToken)
    {
        var resolved = new Dictionary<string, TaxRateTaxUnitValueDto>(StringComparer.Ordinal);
        var withUnit = offered.Where(country => country.TaxUnitName is not null).ToArray();
        if (withUnit.Length == 0)
        {
            return resolved;
        }

        var values = await taxUnitValues.ListAsync(null, cancellationToken);
        if (!values.Any(value => withUnit.Any(country => country.Country == value.Country)))
        {
            return resolved;
        }

        var year = (await tenantClock.GetAsync(tenantId, cancellationToken)).Today.Year;
        foreach (var country in withUnit)
        {
            if (TaxUnitValues.Resolve(values, country.Country, year) is { } unit)
            {
                resolved[country.Country] = new TaxRateTaxUnitValueDto(unit.Year, unit.Value, unit.Year == year);
            }
        }

        return resolved;
    }
}
