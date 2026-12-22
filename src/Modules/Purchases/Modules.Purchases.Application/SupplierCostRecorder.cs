using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Lo que deja confirmar una orden <b>externa</b> en los vínculos de ese proveedor (tarjeta 615, CA-3): el costo confirmado de cada
/// línea va al vínculo del proveedor con esa variante propia, y si el vínculo no existía se crea (sin código: la línea guarda el propio,
/// no el del proveedor) y queda como preferido si es el primero de la variante (<see cref="SupplierProductPreference"/>).
/// <para><b>Corre dentro de la transacción del llamador</b>, antes de su guardado: lo llaman los <b>dos</b> caminos que confirman una
/// orden externa, <c>ConfirmPurchaseOrderHandler</c> y <c>TransitionPurchaseOrderHandler</c> cuando enviar la confirma al enviar
/// (ajuste <c>AutoConfirmOnSend</c>). Una orden vinculada no hace nada: la confirma el mayorista y su costo sale de su lista. Una línea
/// rechazada (cantidad confirmada 0) no cuenta, y una variante que ya no existe no deja un vínculo huérfano.</para>
/// <para><b>Proveedor vinculado después de enviar</b> (tarjeta 680): la orden sigue siendo externa, pero el proveedor hoy es un mayorista.
/// Un vínculo con variante del mayorista (<see cref="SupplierProductCostReader.IsListCost"/>) no recibe el costo, y si el proveedor
/// no tiene vínculo con la variante no se crea uno externo; un vínculo externo sí lo recibe. La confirmación no falla por esto.</para>
/// <para>No toca Catalog (ni <c>product_variant_costs</c> ni el margen) y no emite auditoría propia del vínculo: esa acción registra sólo
/// lo que hace una persona (tarjeta 627), y la cubre <c>purchases.order.confirmed</c>.</para>
/// </summary>
public sealed class SupplierCostRecorder(
    ISupplierProductRepository supplierProducts,
    IPurchasesSupplierLookup suppliers,
    IPurchasesCatalogLookup catalog,
    SupplierProductPreference preference)
{
    public async Task RecordAsync(PurchaseOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.IsLinked)
        {
            return;
        }

        // Un costo por variante: si dos líneas traen la misma, vale la última.
        var costs = order.Lines
            .Where(line => line.VariantId is not null && line.ConfirmedQuantity is > 0m && line.ConfirmedUnitCost is not null)
            .GroupBy(line => line.VariantId!.Value)
            .ToDictionary(group => group.Key, group => group.Last().ConfirmedUnitCost!.Value);
        if (costs.Count == 0)
        {
            return;
        }

        var existing = await catalog.FindVariantsAsync(order.TenantId, [.. costs.Keys], cancellationToken);
        var variantIds = costs.Keys.Where(existing.ContainsKey).ToArray();
        if (variantIds.Length == 0)
        {
            return;
        }

        // Manda el vínculo vigente del proveedor, no la foto de la orden: pudo vincularse con un mayorista después de enviarla. Se lee
        // una vez, antes del candado. Si se vincula entre esta lectura y el commit el costo se escribe como antes: no se cierra (Compras y
        // Proveedores no comparten candado de vinculación) y es inocuo, porque la lectura nunca usa la fila de un costo de lista.
        var supplier = await suppliers.FindAsync(order.TenantId, order.SupplierId, cancellationToken);

        // El candado de todas las variantes va antes de bloquear sus filas: un alta o un cambio de preferido de la misma variante espera.
        await supplierProducts.LockVariantsAsync(order.TenantId, variantIds, cancellationToken);
        var links = await supplierProducts.FindBySupplierVariantsForUpdateAsync(
            order.TenantId, order.SupplierId, variantIds, cancellationToken);

        foreach (var variantId in variantIds)
        {
            var cost = costs[variantId];
            var current = links.Where(link => link.VariantId == variantId).ToList();
            if (current.Count > 0)
            {
                // Si el proveedor tiene varios vínculos hacia esa variante, todos los de costo guardado reciben el costo; el de lista
                // de un mayorista vinculado no se toca (su costo sale de su lista).
                foreach (var link in current.Where(link => !SupplierProductCostReader.IsListCost(link, supplier)))
                {
                    link.RecordCost(SupplierCost.From(cost, order.Currency), now);
                }

                continue;
            }

            // Un mayorista vinculado se vincula por el catálogo del mayorista: un externo para él lo rechazaría el POST (422). El
            // costo confirmado queda en la línea de la orden.
            if (supplier?.LinkedTenantId is not null)
            {
                continue;
            }

            var created = SupplierProduct.ForExternal(
                order.TenantId, order.SupplierId, variantId, null, SupplierCost.From(cost, order.Currency), now);
            supplierProducts.Add(created);
            await preference.MarkIfFirstAsync(created, now, cancellationToken);
        }
    }
}
