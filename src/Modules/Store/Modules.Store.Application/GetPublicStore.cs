using BuildingBlocks.Application;

namespace Modules.Store.Application;

public sealed record GetPublicStoreQuery(string Host) : IQuery<PublicStoreDto>;

public sealed class GetPublicStoreHandler(
    StorefrontResolver resolver,
    IStoreFileLookup files,
    IStoreCatalogReader catalog)
    : IQueryHandler<GetPublicStoreQuery, PublicStoreDto>
{
    public async Task<PublicStoreDto> HandleAsync(GetPublicStoreQuery query, CancellationToken cancellationToken)
    {
        var (store, tenant) = await resolver.ResolveAsync(query.Host, cancellationToken);

        var desktopBannerUrl = store.DesktopBannerFileId is { } desktopId
            ? await files.FindDesktopBannerAsync(store.TenantId, desktopId, cancellationToken)
            : null;
        var mobileBannerUrl = store.MobileBannerFileId is { } mobileId
            ? await files.FindMobileBannerAsync(store.TenantId, mobileId, cancellationToken)
            : null;
        var icon = store.IconFileId is { } iconId
            ? await files.FindPublicIconAsync(store.TenantId, iconId, cancellationToken)
            : null;
        var regional = tenant.Regional;

        return new PublicStoreDto(
            store.Name ?? tenant.DisplayName,
            tenant.LogoUrl,
            store.ResolveColors() is { } colors ? StoreColorMapping.ToDto(colors) : null,
            new PublicBannerDto(store.BannerText, desktopBannerUrl, mobileBannerUrl),
            icon is null ? null : new PublicStoreIconDto(icon.Url192, icon.Url512, icon.Url180),
            PublicStoreContactDto.From(store.Contact),
            store.DataPolicyUrl,
            store.PricingMode.ToString(),
            store.ShowPrices,
            store.CurrenciesForVisitors(),
            store.PrimaryCurrency,
            store.SalesCountries.ToList(),
            await FeaturedAsync(store, cancellationToken),
            new PublicRegionalFormatDto(
                regional.TimeZone, regional.DateFormat, regional.NumberFormat, regional.DefaultCurrency, regional.Country),
            store.PaymentMethods.Enabled().Select(method => method.ToString()).ToList(),
            HomeDeliveryOf(store),
            StorePickupOf(store),
            new StoreCheckoutFieldsDto(store.CheckoutFields.EmailRequired, store.CheckoutFields.DocumentRequired));
    }

    private static PublicHomeDeliveryDto? HomeDeliveryOf(Domain.OnlineStore store) =>
        store.DeliveryMethods.Accepts(Domain.StoreDeliveryMethod.HomeDelivery)
            ? new PublicHomeDeliveryDto(
                store.Currencies.Select(c => new PublicShippingPriceDto(c.Currency, c.ShippingPrice)).ToList())
            : null;

    private static PublicStorePickupDto? StorePickupOf(Domain.OnlineStore store) =>
        store.DeliveryMethods.Accepts(Domain.StoreDeliveryMethod.StorePickup)
            ? new PublicStorePickupDto(store.PickupPoints
                .Where(point => point.IsActive)
                .Select(point => new PublicPickupPointDto(
                    point.Id, point.Name, point.Address, point.CityName, point.Schedule))
                .ToList())
            : null;

    // Una destacada sobrevive si tiene productos (acumulados) en CUALQUIER moneda de la tienda; la app la cruza después con la que el
    // visitante eligió. Las borradas se descartan sin avisar y el orden guardado manda.
    private async Task<IReadOnlyList<StoreFeaturedCategoryDto>> FeaturedAsync(
        Domain.OnlineStore store, CancellationToken cancellationToken)
    {
        if (store.FeaturedCategoryIds.Count == 0)
        {
            return [];
        }

        var tree = (await catalog.CategoryTreeAsync(store.TenantId, cancellationToken))
            .Select(node => (node.Id, node.Name, node.ParentId))
            .ToList();
        var withProducts = new HashSet<Guid>();
        foreach (var currency in store.CurrenciesForVisitors())
        {
            var direct = await catalog.CategoriesAsync(store.TenantId, currency, cancellationToken);
            withProducts.UnionWith(PublicCategoryTree.Build(direct, tree).Select(node => node.Id));
        }

        var names = tree.ToDictionary(node => node.Id, node => node.Name);
        return store.FeaturedCategoryIds
            .Where(id => withProducts.Contains(id) && names.ContainsKey(id))
            .Select(id => new StoreFeaturedCategoryDto(id, names[id]))
            .ToList();
    }
}
