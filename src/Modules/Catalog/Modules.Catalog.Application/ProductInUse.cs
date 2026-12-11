using BuildingBlocks.Application;

namespace Modules.Catalog.Application;

// 409 por el mapeo central (ApiExceptionHandler), no un status armado a mano; mismo patrón que OptionInUse.
internal static class ProductInUse
{
    public static ResourceConflictException Create() =>
        new(
            "catalog.product.in_use",
            "The product has at least one variant used by the warehouse: deactivate it instead.");
}
