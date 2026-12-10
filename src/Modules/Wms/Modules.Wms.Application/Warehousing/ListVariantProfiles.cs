using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record VariantProfilePageDto(IReadOnlyList<VariantProfileDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>El término se recorta; vacío es «todas».</summary>
public sealed record ListVariantProfilesQuery(Guid TenantId, string? Search, int Page, int PageSize) : IQuery<VariantProfilePageDto>;

public sealed class ListVariantProfilesValidator : AbstractValidator<ListVariantProfilesQuery>
{
    public ListVariantProfilesValidator() =>
        RuleFor(query => query.Search).MaximumLength(SearchWmsVariantsValidator.SearchMaxLength);
}

/// <summary>
/// G-1: el listado paginado de perfiles logísticos. Recorre <b>todas</b> las variantes del catálogo (activas o no: una variante dada de baja
/// puede seguir con existencias) y a cada una le pone su perfil guardado o, si no tiene, el perfil por defecto calculado en memoria con
/// <c>Version = 0</c>, como el lote (<see cref="GetVariantProfilesHandler"/>): un GET no escribe, salvo el provisioner.
/// </summary>
public sealed class ListVariantProfilesHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsProvisioner provisioner,
    IWmsCatalogReader catalog,
    IVariantProfileRepository profiles,
    IVariantStockProbe stockProbe,
    IClock clock,
    IValidator<ListVariantProfilesQuery> validator)
    : IQueryHandler<ListVariantProfilesQuery, VariantProfilePageDto>
{
    public async Task<VariantProfilePageDto> HandleAsync(ListVariantProfilesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await provisioner.EnsureAsync(query.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var result = await catalog.SearchVariantsAsync(
            query.TenantId, search, activeOnly: false, onlyVariantIds: null, page, pageSize, cancellationToken);
        if (result.Items.Count == 0)
        {
            return new VariantProfilePageDto([], page, pageSize, result.TotalCount);
        }

        var ids = result.Items.Select(item => item.VariantId).ToArray();
        var saved = (await profiles.ListAsync(query.TenantId, ids, cancellationToken)).ToDictionary(profile => profile.VariantId);
        // Una consulta para toda la página, no una por variante.
        var withStock = await stockProbe.HasStockForManyAsync(query.TenantId, ids, cancellationToken);
        var now = clock.UtcNow;

        var items = new List<VariantProfileDto>(result.Items.Count);
        foreach (var variant in result.Items)
        {
            var hasStock = withStock.Contains(variant.VariantId);
            if (saved.TryGetValue(variant.VariantId, out var profile))
            {
                items.Add(VariantProfileDtoMapper.ToDto(profile, variant, hasStock, stored: true));
                continue;
            }

            var fallback = VariantLogisticsProfile.CreateDefault(
                query.TenantId,
                variant.VariantId,
                variant.ProductId,
                variant.PackagingUnits,
                VariantLogisticsProfile.DefaultPrecisionFor(variant.SalesUnit),
                now);
            items.Add(VariantProfileDtoMapper.ToDto(fallback, variant, hasStock, stored: false));
        }

        return new VariantProfilePageDto(items, page, pageSize, result.TotalCount);
    }
}
