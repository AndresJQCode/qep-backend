using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ListProductSuppliersQuery(Guid TenantId, Guid ProductId) : IQuery<ProductSuppliersDto>;

/// <summary>
/// Los proveedores de un producto propio (tarjeta 615): a quién se le compra, a qué costo, cuál es el preferido y cuánto ha entrado de
/// cada uno. Exige <c>purchases.order.read</c> en el tenant activo (403, nunca 404: el handler revalida lo que la política ya pidió) y
/// responde 404 <c>catalog.product.not_found</c> si el producto no es del tenant. Una lista vacía es 200 con <c>items: []</c>. La
/// lectura nunca falla porque un mayorista ocultó sus precios o su relación se cerró (<see cref="ProductSuppliersReader"/>).
/// </summary>
public sealed class ListProductSuppliersHandler(IExecutionContext executionContext, ProductSuppliersReader reader)
    : IQueryHandler<ListProductSuppliersQuery, ProductSuppliersDto>
{
    public async Task<ProductSuppliersDto> HandleAsync(ListProductSuppliersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderRead);

        return await reader.ReadAsync(query.TenantId, query.ProductId, cancellationToken)
            ?? throw PurchasesConflicts.ProductNotFound(query.ProductId);
    }
}
