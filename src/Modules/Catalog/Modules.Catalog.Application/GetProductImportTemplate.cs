using BuildingBlocks.Application;
using BuildingBlocks.Domain.Taxes;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

public sealed record GetProductImportTemplateQuery(Guid TenantId) : IQuery<ProductImportTemplateFile>;

/// <summary>
/// La plantilla de importación de productos (tarjeta 549): una columna <c>Precio base</c> por cada moneda en uso del tenant más su moneda
/// por defecto (un tenant sin productos todavía tiene que poder cargar el primero), en el orden del catálogo de monedas, y la lista de
/// las tasas de impuesto que una fila puede nombrar: las activas que suman (IVA), las mismas que un producto admite. Con el mismo
/// permiso que importar: quien descarga la plantilla es quien va a subirla.
/// </summary>
public sealed class GetProductImportTemplateHandler(
    IExecutionContext executionContext,
    ICurrenciesInUse currenciesInUse,
    ITenantDefaultCurrency defaultCurrency,
    ITaxRateRepository taxRateRepository,
    IProductImportTemplateBuilder templateBuilder)
    : IQueryHandler<GetProductImportTemplateQuery, ProductImportTemplateFile>
{
    public async Task<ProductImportTemplateFile> HandleAsync(
        GetProductImportTemplateQuery query, CancellationToken cancellationToken)
    {
        CatalogAuthorization.EnsureAuthorized(executionContext, query.TenantId, CatalogPermissions.ProductManage);

        var currencies = (await currenciesInUse.GetAsync(query.TenantId, cancellationToken))
            .Append(await defaultCurrency.GetAsync(query.TenantId, cancellationToken))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(Currencies.OrderOf)
            .ToArray();

        var taxRateNames = (await taxRateRepository.ListAsync(query.TenantId, cancellationToken))
            .Where(rate => rate.IsActive && rate.Behavior == TaxBehavior.Adds)
            .Select(rate => rate.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ProductImportTemplateFile(templateBuilder.Build(currencies, taxRateNames), ProductSheetColumns.TemplateFileName);
    }
}
