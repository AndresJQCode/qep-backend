using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// La transacción que comparten <c>confirm</c> y <c>split</c> (tarjeta 619, CA-2 a CA-6): <b>el único lugar</b> que resuelve una
/// revisión. <c>confirm</c> es un <c>split</c> sin movimientos. Los handlers autorizan (y <c>split</c> valida la forma) y llaman acá.
/// Orden, y por qué:
/// <list type="number">
/// <item>El producto existe (404) y tiene revisión pendiente, con todos los orígenes que se piden mover (409), antes de abrir nada.</item>
/// <item>Una <b>sola</b> transacción de <see cref="IPurchasesUnitOfWork"/>: una falla en cualquier paso deshace todo, también los
/// productos creados (CA-3).</item>
/// <item>El candado de las variantes (la revisada y las elegidas) en una <b>sola</b> llamada, que las ordena por id. Va <b>antes</b> que las
/// filas (tarjeta 690): es el orden de quien quita o prefiere un vínculo, y con el contrario dos peticiones se abrazaban (<c>40P01</c>).</item>
/// <item>Las filas de los orígenes, <c>FOR UPDATE</c> por proveedor en orden de id (bloquea los vínculos huérfanos que se reutilizan).</item>
/// <item><b>Vuelve a leer la revisión con los candados tomados:</b> si ya no está pendiente, o falta un origen de <c>moves</c>, 409.
/// Aquí pierde la segunda persona (CA-6): sin esta relectura, las dos crearían sus vínculos y productos.</item>
/// <item>Las variantes elegidas existen (422) y los códigos nuevos están libres (409). Va <b>después</b> de la relectura: si fuera
/// antes, quien pierde la carrera recibiría <c>code_taken</c> por el producto que acaba de crear quien ganó.</item>
/// <item>Crea los productos nuevos por <see cref="IPurchasesCatalogWriter"/>, que enrola Catalog en esta transacción, con el costo y la
/// moneda de la compra más reciente del origen y sin precio de venta.</item>
/// <item>Vincula <b>cada</b> origen pendiente con su destino (el del <c>move</c>, o el producto revisado) y marca el preferido por
/// <see cref="SupplierProductPreference.MarkFirstAsync"/>, el único que lo decide.</item>
/// <item>Con movimientos, corrige las órdenes (<see cref="CorrectOrdersAsync"/>), sin mover stock (CA-4 y CA-5).</item>
/// <item>Audita en la misma transacción, guarda y confirma.</item>
/// <item>Ya confirmada, copia la foto de los productos creados.</item>
/// </list>
/// Si otra persona vinculó un origen por otra ruta (<c>POST /supplier-products</c>, vincular una línea), choca el índice único del
/// vínculo: <c>PurchasesUnitOfWork</c> lo traduce y acá, <b>ya fuera de la transacción</b>, es el mismo 409 de «ya resuelto».
/// <para><b>Orden de candados</b> (el de vincular una línea y confirmar una orden, tarjeta 690): variantes, filas de vínculos, filas de
/// órdenes, <c>inbound-source</c> del WMS y, al guardar, el proveedor. Eliminar un proveedor toma variantes, proveedor y filas.</para>
/// </summary>
public sealed class ProductReviewResolver(
    IExecutionContext executionContext,
    IClock clock,
    ProductReviewReader reviews,
    IPurchasesCatalogLookup catalog,
    ISupplierProductRepository supplierProducts,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    SupplierProductPreference preference,
    IPurchaseOrderRepository orders,
    IStartedReceptions startedReceptions,
    IPurchasesCatalogWriter catalogWriter,
    OwnCodeSuggester codes,
    IPurchasesSupplierLookup suppliers,
    CreatedProductImageCopier imageCopier)
{
    private static readonly string[] LinesField = ["lines"];

    public async Task ResolveAsync(
        Guid tenantId, Guid variantId, IReadOnlyList<ProductReviewMove> moves, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(moves);
        if (!(await catalog.FindVariantsAsync(tenantId, [variantId], cancellationToken)).ContainsKey(variantId))
        {
            throw PurchasesConflicts.ProductNotFound(variantId);
        }

        if (await reviews.FindAsync(tenantId, variantId, cancellationToken) is not { } pending || !Covers(pending, moves))
        {
            throw PurchasesConflicts.ProductReviewResolved();
        }

        IReadOnlyList<PendingProductImage> images;
        try
        {
            images = await ApplyAsync(tenantId, pending, moves, cancellationToken);
        }
        catch (SupplierProductLinkConflictException)
        {
            // La transacción ya se deshizo: otra persona vinculó uno de los orígenes por otra ruta.
            throw PurchasesConflicts.ProductReviewResolved();
        }

        // La foto es un archivo de Storage: se copia después del commit y una falla no cambia la respuesta. Con CancellationToken.None
        // porque lo resuelto ya está confirmado: una petición abortada ahora no debe dejar la copia a medias ni terminar en 500.
        if (images.Count > 0)
        {
            await imageCopier.CopyAsync(images, clock.UtcNow, CancellationToken.None);
        }
    }

    // Todo origen que se pide mover sigue pendiente en el producto.
    private static bool Covers(ProductReview review, IReadOnlyList<ProductReviewMove> moves) =>
        moves.All(move => review.Sources.Any(source => Matches(source, move)));

    private static bool Matches(ProductReviewSource source, ProductReviewMove move) =>
        source.SupplierId == move.SupplierId && source.SupplierVariantId == move.SupplierVariantId;

    private async Task<IReadOnlyList<PendingProductImage>> ApplyAsync(
        Guid tenantId, ProductReview pending, IReadOnlyList<ProductReviewMove> moves, CancellationToken cancellationToken)
    {
        var variantId = pending.Product.VariantId;
        // Sin confirmar la transacción, liberarla deshace todo: un 409, un 422 o un 412 no dejan nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Tarjeta 690: primero las variantes y después las filas, el mismo orden de quien quita o prefiere un vínculo (variante → fila).
        // Las variantes que hay que bloquear se saben antes de abrir la transacción: la revisada y las elegidas.
        await supplierProducts.LockVariantsAsync(
            tenantId, [variantId, .. moves.Where(move => move.VariantId is not null).Select(move => move.VariantId!.Value)], cancellationToken);

        var existing = new List<SupplierProduct>();
        foreach (var supplier in pending.Sources.GroupBy(source => source.SupplierId).OrderBy(group => group.Key))
        {
            existing.AddRange(await supplierProducts.FindManyForUpdateAsync(
                tenantId, supplier.Key, [.. supplier.Select(source => source.SupplierVariantId)], cancellationToken));
        }

        // Con los candados tomados: quien perdió la carrera ve aquí lo que la otra persona dejó confirmado.
        var current = await reviews.FindAsync(tenantId, variantId, cancellationToken);
        if (current is null || !Covers(current, moves))
        {
            throw PurchasesConflicts.ProductReviewResolved();
        }

        await EnsureChosenVariantsExistAsync(tenantId, moves, cancellationToken);
        await EnsureNewCodesAreFreeAsync(tenantId, moves, cancellationToken);

        var now = clock.UtcNow;
        var destinations = new Dictionary<(Guid SupplierId, Guid SupplierVariantId), (Guid VariantId, bool Created)>();
        var images = new List<PendingProductImage>();
        var supplierTenants = await SupplierTenantsAsync(tenantId, moves, cancellationToken);
        for (var index = 0; index < moves.Count; index++)
        {
            var move = moves[index];
            var source = current.Sources.Single(candidate => Matches(candidate, move));
            if (move.VariantId is { } chosen)
            {
                destinations[(source.SupplierId, source.SupplierVariantId)] = (chosen, false);
                continue;
            }

            var entry = await CreateProductAsync(tenantId, index, source, move.NewProduct!, now, cancellationToken);
            destinations[(source.SupplierId, source.SupplierVariantId)] = (entry.VariantId, true);
            if (supplierTenants.TryGetValue(source.SupplierId, out var supplierTenantId))
            {
                images.Add(new PendingProductImage(tenantId, supplierTenantId, source.SupplierVariantId, entry.ProductId));
            }
        }

        var links = new List<SupplierProduct>(current.Sources.Count);
        var created = new Dictionary<SupplierProductId, bool>();
        foreach (var source in current.Sources)
        {
            var (destination, isNew) = destinations.GetValueOrDefault((source.SupplierId, source.SupplierVariantId), (variantId, false));
            // Una fila que ya está acá es un vínculo huérfano (el pendiente y el vigente no son orígenes): se completa y no se duplica.
            var link = existing.FirstOrDefault(row => row.SupplierId == source.SupplierId && row.SupplierVariantId == source.SupplierVariantId);
            if (link is null)
            {
                link = SupplierProduct.LinkedTo(tenantId, source.SupplierId, source.SupplierVariantId, source.Code, destination, now);
                supplierProducts.Add(link);
            }
            else
            {
                link.LinkTo(destination, now);
            }

            links.Add(link);
            created[link.Id] = isNew;
        }

        await preference.MarkFirstAsync(links, now, cancellationToken);
        if (moves.Count > 0)
        {
            await CorrectOrdersAsync(tenantId, variantId, moves, destinations, now, cancellationToken);
        }

        foreach (var link in links)
        {
            auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SupplierProductLinked,
                PurchasesAuditActions.Resources.SupplierProduct,
                link.Id.ToString(),
                "success",
                ["supplierId", "supplierVariantId", created[link.Id] ? "newProduct" : "variantId"],
                now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return images;
    }

    // Una variante de otro tenant (o inexistente) es un error del campo de su movimiento, no un código nuevo ni un 404.
    private async Task EnsureChosenVariantsExistAsync(
        Guid tenantId, IReadOnlyList<ProductReviewMove> moves, CancellationToken cancellationToken)
    {
        var chosen = moves.Where(move => move.VariantId is not null).Select(move => move.VariantId!.Value).Distinct().ToArray();
        if (chosen.Length == 0)
        {
            return;
        }

        var found = await catalog.FindVariantsAsync(tenantId, chosen, cancellationToken);
        var failures = moves
            .Select((move, index) => (move, index))
            .Where(pair => pair.move.VariantId is { } id && !found.ContainsKey(id))
            .Select(pair => new ValidationFailure($"Moves[{pair.index}].VariantId", "The variant does not exist."))
            .ToList();
        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    // El primer movimiento con un código en uso (en el catálogo o en un vínculo pendiente) o repetido en el cuerpo recibe el 409 de su
    // campo. Una sola lectura de códigos.
    private async Task EnsureNewCodesAreFreeAsync(
        Guid tenantId, IReadOnlyList<ProductReviewMove> moves, CancellationToken cancellationToken)
    {
        var wanted = moves
            .Select((move, index) => (move, index))
            .Where(pair => pair.move.NewProduct is not null)
            .Select(pair => (pair.index, code: pair.move.NewProduct!.Code!.Trim()))
            .ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var taken = await codes.TakenAsync(tenantId, [.. wanted.Select(pair => pair.code).Distinct(StringComparer.Ordinal)], null, cancellationToken);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, code) in wanted)
        {
            if (taken.Contains(code) || !seen.Add(code))
            {
                throw new OwnCodeTakenException(CodeFieldOf(index));
            }
        }
    }

    private static string CodeFieldOf(int index) => $"moves[{index}].newProduct.code";

    private async Task<PurchasesCatalogEntry> CreateProductAsync(
        Guid tenantId,
        int index,
        ProductReviewSource source,
        NewSupplierProductRequest product,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            return await catalogWriter.CreateVariantAsync(
                new PurchasesCatalogDraft(tenantId, product.Code!.Trim(), product.Name!.Trim(), source.Currency, source.UnitCost, now),
                cancellationToken);
        }
        catch (BuildingBlocks.Domain.DomainException exception) when (exception.Code == PurchasesErrorCodes.OwnCodeTaken)
        {
            // Otra persona tomó el código entre la consulta y el alta.
            throw new OwnCodeTakenException(CodeFieldOf(index), exception);
        }
    }

    // Sólo un mayorista que sigue vinculado deja foto que copiar.
    private async Task<IReadOnlyDictionary<Guid, Guid>> SupplierTenantsAsync(
        Guid tenantId, IReadOnlyList<ProductReviewMove> moves, CancellationToken cancellationToken)
    {
        if (!moves.Any(move => move.NewProduct is not null))
        {
            return new Dictionary<Guid, Guid>();
        }

        var found = await suppliers.FindManyAsync(
            tenantId, [.. moves.Where(move => move.NewProduct is not null).Select(move => move.SupplierId).Distinct()], cancellationToken);
        return found
            .Where(pair => pair.Value.LinkedTenantId is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.LinkedTenantId!.Value);
    }

    // CA-4 y CA-5: las órdenes Confirmed con una línea de esos orígenes en el producto revisado pasan a su producto nuevo, salvo las que
    // ya tienen documento de entrada en el WMS (ahí quedó copiada la variante vieja: se corrige con un ajuste en Bodega). Las recibidas
    // no salen de la consulta: su stock ya entró. Nada se escribe en el WMS ni en el stock.
    private async Task CorrectOrdersAsync(
        Guid tenantId,
        Guid variantId,
        IReadOnlyList<ProductReviewMove> moves,
        Dictionary<(Guid SupplierId, Guid SupplierVariantId), (Guid VariantId, bool Created)> destinations,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // El supplierVariantId es del mayorista de cada proveedor: dos proveedores pueden repetirlo, así que la clave es (proveedor, id).
        var targets = moves.ToDictionary(
            move => (move.SupplierId, move.SupplierVariantId), move => destinations[(move.SupplierId, move.SupplierVariantId)].VariantId);
        var confirmed = await orders.ListConfirmedByVariantForUpdateAsync(tenantId, variantId, cancellationToken);
        if (confirmed.Count == 0)
        {
            return;
        }

        var started = await startedReceptions.LockAndFindAsync(
            tenantId, [.. confirmed.Select(order => order.Id.Value).Order()], cancellationToken);
        foreach (var order in confirmed.Where(order => !started.Contains(order.Id.Value)))
        {
            var ofSupplier = targets
                .Where(pair => pair.Key.SupplierId == order.SupplierId)
                .ToDictionary(pair => pair.Key.SupplierVariantId, pair => pair.Value);
            if (!order.MoveLinesToVariants(variantId, ofSupplier, now))
            {
                continue;
            }

            auditPublisher.Publish(
                tenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.OrderLineLinked,
                PurchasesAuditActions.Resources.PurchaseOrder,
                order.Id.ToString(),
                "success",
                LinesField,
                now);
        }
    }
}
