using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// El <b>único</b> lugar que decide el proveedor preferido automático de una variante propia (tarjeta 615, CA-2): el primer vínculo
/// que llega a una variante queda como preferido, y uno que llega después no le quita el lugar. Lo llaman todos los caminos que dejan un
/// vínculo con variante: el alta (las dos formas), vincular una línea, completar un vínculo pendiente al confirmar el mayorista y
/// guardar el costo confirmado de una orden externa.
/// <para>Exige la transacción del llamador abierta: toma el candado de la variante (<see cref="ISupplierProductRepository.LockVariantsAsync"/>)
/// <b>antes</b> de contar los demás vínculos, o dos primeros vínculos a la vez se creen los dos el primero. El índice único parcial
/// <c>IX_supplier_products_tenant_preferred</c> es la última red. Cambiar de preferido (<c>PUT …/preferred</c>) no pasa por acá: es una
/// decisión de una persona sobre una lista que acaba de ver.</para>
/// </summary>
public sealed class SupplierProductPreference(ISupplierProductRepository supplierProducts)
{
    /// <summary>
    /// Marca <paramref name="link"/> como preferido si ningún otro vínculo apunta a su variante. Un vínculo pendiente no tiene variante y
    /// no se marca. No guarda: lo hace el llamador, en el mismo guardado del vínculo.
    /// </summary>
    public async Task MarkIfFirstAsync(SupplierProduct link, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.VariantId is not { } variantId)
        {
            return;
        }

        await supplierProducts.LockVariantsAsync(link.TenantId, [variantId], cancellationToken);
        var others = await supplierProducts.ListByVariantsAsync(link.TenantId, [variantId], cancellationToken);
        if (others.Any(other => other.Id != link.Id))
        {
            return;
        }

        link.SetPreferred(true, now);
    }
}
