using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Una variante del selector de productos del WMS. <c>BaseUom</c> sale del perfil logístico y, sin perfil guardado, de
/// <see cref="WmsDefaults.BaseUom"/>, como en el resto de la consola.</summary>
public sealed record WmsVariantDto(
    Guid VariantId, Guid ProductId, string ProductName, string VariantName, string Code, string? Barcode, string BaseUom);

public sealed record WmsVariantPageDto(IReadOnlyList<WmsVariantDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>El término se recorta; vacío es «todas».</summary>
public sealed record SearchWmsVariantsQuery(Guid TenantId, string? Search, int Page, int PageSize) : IQuery<WmsVariantPageDto>;

/// <summary>Un término largo es un 422 <c>validation.failed</c> con la clave <c>Search</c>, no un patrón enorme contra la base.</summary>
public sealed class SearchWmsVariantsValidator : AbstractValidator<SearchWmsVariantsQuery>
{
    public const int SearchMaxLength = 100;

    public SearchWmsVariantsValidator() => RuleFor(query => query.Search).MaximumLength(SearchMaxLength);
}

/// <summary>
/// G-2: buscar variantes sin <c>catalog.product.read</c>, para que un rol de bodega pueda elegir productos en ajustes, perfiles y
/// movimientos. Sólo variantes activas de productos activos; busca por nombre del producto, código y código de barras exacto.
/// </summary>
public sealed class SearchWmsVariantsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsCatalogReader catalog,
    IVariantProfileRepository profiles,
    IValidator<SearchWmsVariantsQuery> validator)
    : IQueryHandler<SearchWmsVariantsQuery, WmsVariantPageDto>
{
    public async Task<WmsVariantPageDto> HandleAsync(SearchWmsVariantsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var result = await catalog.SearchVariantsAsync(
            query.TenantId, search, activeOnly: true, onlyVariantIds: null, page, pageSize, cancellationToken);

        // Una sola lectura de perfiles por página.
        var baseUoms = result.Items.Count == 0
            ? new Dictionary<Guid, string>()
            : (await profiles.ListAsync(query.TenantId, [.. result.Items.Select(item => item.VariantId)], cancellationToken))
                .ToDictionary(profile => profile.VariantId, profile => profile.BaseUom.Value);
        return new WmsVariantPageDto(
            [
                .. result.Items.Select(item => new WmsVariantDto(
                    item.VariantId,
                    item.ProductId,
                    item.ProductName,
                    item.VariantName,
                    item.Code,
                    item.Barcode,
                    baseUoms.GetValueOrDefault(item.VariantId) ?? WmsDefaults.BaseUom)),
            ],
            page,
            pageSize,
            result.TotalCount);
    }
}
