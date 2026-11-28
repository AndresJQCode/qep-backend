using BuildingBlocks.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

/// <summary>
/// ¿Ya usa otro producto del tenant este código o este código de barras? Lo pregunta el formulario de producto mientras
/// se escribe (tarjeta JOCs7vNS), para marcar el input en rojo antes de guardar.
/// </summary>
/// <param name="ExcludeProductId">Al editar, el producto que se está editando: ninguna de sus variantes cuenta como
/// dueña. Los duplicados entre variantes del mismo producto ya los marca el guardado.</param>
public sealed record GetProductIdentifierAvailabilityQuery(
    Guid TenantId,
    string? Code,
    string? Barcode,
    Guid? ExcludeProductId) : IQuery<ProductIdentifierAvailabilityDto>;

/// <summary>
/// BFF: un endpoint y no el listado filtrado, porque <c>GET /products?code=</c> es parcial, insensible a mayúsculas y
/// paginado, y el formulario necesita la misma respuesta que daría el índice único al guardar. Cada lado es
/// <c>null</c> cuando no se preguntó, para que la pantalla no confunda «libre» con «no consultado».
/// </summary>
public sealed record ProductIdentifierAvailabilityDto(
    IdentifierAvailabilityDto? Code,
    IdentifierAvailabilityDto? Barcode);

/// <param name="Value">El valor recortado, el mismo que guardaría el dominio: la pantalla lo compara con lo que tiene
/// escrito para descartar una respuesta que llegó tarde.</param>
/// <param name="TakenBy"><c>null</c> cuando está libre.</param>
public sealed record IdentifierAvailabilityDto(
    string Value,
    bool Taken,
    IdentifierOwnerDto? TakenBy);

/// <param name="VariantName">El nombre visible del catálogo (<see cref="VariantDisplayName"/>), armado acá y nunca en
/// el cliente: el formato de las opciones es del backend.</param>
public sealed record IdentifierOwnerDto(
    Guid ProductId,
    string ProductName,
    string VariantName);

public sealed class GetProductIdentifierAvailabilityHandler(
    IProductRepository productRepository,
    IOptionDefinitionRepository optionRepository,
    IExecutionContext executionContext)
    : IQueryHandler<GetProductIdentifierAvailabilityQuery, ProductIdentifierAvailabilityDto>
{
    public async Task<ProductIdentifierAvailabilityDto> HandleAsync(
        GetProductIdentifierAvailabilityQuery query, CancellationToken cancellationToken)
    {
        // Sólo quien crea o edita productos: es una ayuda del formulario, no una búsqueda del catálogo.
        CatalogAuthorization.EnsureAuthorized(executionContext, query.TenantId, CatalogPermissions.ProductManage);

        // Recortados como los recorta el dominio al guardar (ProductVariant.NormalizeCode / NormalizeBarcode).
        var code = string.IsNullOrWhiteSpace(query.Code) ? null : query.Code.Trim();
        var barcode = string.IsNullOrWhiteSpace(query.Barcode) ? null : query.Barcode.Trim();

        if (code is null && barcode is null)
        {
            throw new CatalogDomainException(
                "catalog.availability.value_required",
                "Send a code, a barcode or both to check their availability.");
        }

        IReadOnlyDictionary<Guid, string>? valueNames = null;

        async Task<IdentifierAvailabilityDto?> CheckAsync(
            string? value,
            int maxLength,
            Func<string, Task<Product?>> find,
            Func<ProductVariant, string, bool> matches)
        {
            if (value is null)
            {
                return null;
            }

            // Más largo que la columna: no puede existir, y el 422 de largo sigue siendo del guardado.
            var owner = value.Length > maxLength ? null : await find(value);
            if (owner is null || (query.ExcludeProductId is { } excluded && owner.Id.Value == excluded))
            {
                return new IdentifierAvailabilityDto(value, Taken: false, TakenBy: null);
            }

            var variant = owner.Variants.First(candidate => matches(candidate, value));
            valueNames ??= await ProductMapping.LoadValueNamesAsync(optionRepository, query.TenantId, cancellationToken);

            return new IdentifierAvailabilityDto(
                value,
                Taken: true,
                new IdentifierOwnerDto(
                    owner.Id.Value,
                    owner.Name,
                    ProductMapping.DisplayNameOf(owner.Name, variant.OptionValueIds, valueNames)));
        }

        // Igualdad exacta y ordinal, como IX_product_variants_tenant_code / _barcode; incluye inactivos, que también
        // chocan con el índice.
        var codeAvailability = await CheckAsync(
            code,
            ProductVariant.CodeMaxLength,
            value => productRepository.FindVariantByCodeAsync(query.TenantId, value, cancellationToken),
            (variant, value) => string.Equals(variant.Code, value, StringComparison.Ordinal));

        var barcodeAvailability = await CheckAsync(
            barcode,
            ProductVariant.BarcodeMaxLength,
            value => productRepository.FindVariantByBarcodeAsync(query.TenantId, value, cancellationToken),
            (variant, value) => string.Equals(variant.Barcode, value, StringComparison.Ordinal));

        return new ProductIdentifierAvailabilityDto(codeAvailability, barcodeAvailability);
    }
}
