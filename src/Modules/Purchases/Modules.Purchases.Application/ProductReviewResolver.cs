using BuildingBlocks.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// La transacción que comparten <c>confirm</c> y <c>split</c> (tarjeta 619, CA-2 a CA-6): <b>el único lugar</b> que resuelve una revisión.
/// Los handlers autorizan y llaman acá. Orden, y por qué:
/// <list type="number">
/// <item>El producto existe (404) y tiene revisión pendiente (409), antes de abrir nada.</item>
/// <item>Una <b>sola</b> transacción de <see cref="IPurchasesUnitOfWork"/>: una falla en cualquier paso deshace todo.</item>
/// <item>Las filas de los orígenes, <c>FOR UPDATE</c> por proveedor en orden de id (bloquea los vínculos huérfanos que se reutilizan).</item>
/// <item>El candado de las variantes (la revisada y las elegidas) en una sola llamada, que las ordena por id.</item>
/// <item><b>Vuelve a leer la revisión con los candados tomados:</b> si ya no está pendiente, 409. Aquí pierde la segunda persona
/// (CA-6): sin esta relectura, las dos crearían sus vínculos y productos.</item>
/// <item>Vincula <b>cada</b> origen pendiente con su destino (un vínculo nuevo, o la fila huérfana completada) y marca el preferido
/// por <see cref="SupplierProductPreference.MarkFirstAsync"/>, el único que lo decide.</item>
/// <item>Audita en la misma transacción, guarda y confirma.</item>
/// </list>
/// Si otra persona vinculó un origen por otra ruta (<c>POST /supplier-products</c>, vincular una línea), choca el índice único del
/// vínculo: <c>PurchasesUnitOfWork</c> lo traduce y acá, <b>ya fuera de la transacción</b>, es el mismo 409 de «ya resuelto».
/// </summary>
public sealed class ProductReviewResolver(
    IExecutionContext executionContext,
    IClock clock,
    ProductReviewReader reviews,
    IPurchasesCatalogLookup catalog,
    ISupplierProductRepository supplierProducts,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    SupplierProductPreference preference)
{
    public async Task ResolveAsync(Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        if (!(await catalog.FindVariantsAsync(tenantId, [variantId], cancellationToken)).ContainsKey(variantId))
        {
            throw PurchasesConflicts.ProductNotFound(variantId);
        }

        if (await reviews.FindAsync(tenantId, variantId, cancellationToken) is not { } pending)
        {
            throw PurchasesConflicts.ProductReviewResolved();
        }

        try
        {
            await ApplyAsync(tenantId, pending, cancellationToken);
        }
        catch (SupplierProductLinkConflictException)
        {
            // La transacción ya se deshizo: otra persona vinculó uno de los orígenes por otra ruta.
            throw PurchasesConflicts.ProductReviewResolved();
        }
    }

    private async Task ApplyAsync(Guid tenantId, ProductReview pending, CancellationToken cancellationToken)
    {
        var variantId = pending.Product.VariantId;
        // Sin confirmar la transacción, liberarla deshace todo: un 409 no deja nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var existing = new List<SupplierProduct>();
        foreach (var supplier in pending.Sources.GroupBy(source => source.SupplierId).OrderBy(group => group.Key))
        {
            existing.AddRange(await supplierProducts.FindManyForUpdateAsync(
                tenantId, supplier.Key, [.. supplier.Select(source => source.SupplierVariantId)], cancellationToken));
        }

        await supplierProducts.LockVariantsAsync(tenantId, [variantId], cancellationToken);

        // Con los candados tomados: quien perdió la carrera ve aquí lo que la otra persona dejó confirmado.
        var current = await reviews.FindAsync(tenantId, variantId, cancellationToken)
            ?? throw PurchasesConflicts.ProductReviewResolved();

        var now = clock.UtcNow;
        var links = new List<SupplierProduct>(current.Sources.Count);
        foreach (var source in current.Sources)
        {
            // Una fila que ya está acá es un vínculo huérfano (el pendiente y el vigente no son orígenes): se completa y no se duplica.
            var link = existing.FirstOrDefault(row => row.SupplierId == source.SupplierId && row.SupplierVariantId == source.SupplierVariantId);
            if (link is null)
            {
                link = SupplierProduct.LinkedTo(tenantId, source.SupplierId, source.SupplierVariantId, source.Code, variantId, now);
                supplierProducts.Add(link);
            }
            else
            {
                link.LinkTo(variantId, now);
            }

            links.Add(link);
        }

        await preference.MarkFirstAsync(links, now, cancellationToken);
        foreach (var link in links)
        {
            auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SupplierProductLinked,
                PurchasesAuditActions.Resources.SupplierProduct,
                link.Id.ToString(),
                "success",
                ["supplierId", "supplierVariantId", "variantId"],
                now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
