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

    /// <summary>
    /// Varios vínculos que se guardan juntos (tarjeta 619): por cada variante propia que <b>no tenía</b> otro vínculo, marca el
    /// <b>primero</b> de <paramref name="links"/> y ninguno de los demás. Llamar <see cref="MarkIfFirstAsync"/> por cada uno marcaría
    /// varios: lee de la base y no ve los que aún no se guardan. Toma el candado de todas las variantes en una sola llamada (que las
    /// ordena por id) y lee los vínculos que ya hay una sola vez; un vínculo de <paramref name="links"/> que ya está en la base (un
    /// huérfano que se reutiliza) no cuenta como «otro». Un vínculo pendiente no tiene variante y no se marca. No guarda.
    /// </summary>
    public async Task MarkFirstAsync(IReadOnlyCollection<SupplierProduct> links, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        var withVariant = links.Where(link => link.VariantId is not null).ToList();
        if (withVariant.Count == 0)
        {
            return;
        }

        var tenantId = withVariant[0].TenantId;
        var variantIds = withVariant.Select(link => link.VariantId!.Value).Distinct().ToArray();
        await supplierProducts.LockVariantsAsync(tenantId, variantIds, cancellationToken);
        var mine = links.Select(link => link.Id).ToHashSet();
        var taken = (await supplierProducts.ListByVariantsAsync(tenantId, variantIds, cancellationToken))
            .Where(other => !mine.Contains(other.Id))
            .Select(other => other.VariantId!.Value)
            .ToHashSet();

        foreach (var first in withVariant.GroupBy(link => link.VariantId!.Value).Where(group => !taken.Contains(group.Key)))
        {
            first.First().SetPreferred(true, now);
        }
    }
}
