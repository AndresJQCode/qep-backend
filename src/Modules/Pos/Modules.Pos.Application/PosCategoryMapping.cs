namespace Modules.Pos.Application;

/// <summary>El armado de las categorías, el mismo para la caja y para el restaurante.</summary>
internal static class PosCategoryMapping
{
    public static PosCategoriesResponse ToResponse(PosCategoryList list) =>
        new(
            list.Items.Select(item => new PosCategoryResponse(
                item.Id, item.Name, item.ParentId, item.ProductCount, item.QuickAccessPosition)).ToArray(),
            list.Total);
}
