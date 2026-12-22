using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Vincular una línea de una orden confirmada por el mayorista con un producto propio (tarjeta 613). Plano, para que el mapa
/// <c>errors</c> del 422 diga <c>variantId</c> y <c>newProduct.code</c>, como el cuerpo.
/// </summary>
public sealed record LinkPurchaseOrderLineCommand(
    Guid TenantId,
    Guid OrderId,
    Guid LineId,
    long ExpectedVersion,
    Guid? VariantId,
    NewSupplierProductRequest? NewProduct) : ICommand<PurchaseOrderDetailDto>
{
    public static LinkPurchaseOrderLineCommand From(
        Guid tenantId, Guid orderId, Guid lineId, long expectedVersion, LinkPurchaseOrderLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, orderId, lineId, expectedVersion, request.VariantId, request.NewProduct);
    }
}

/// <summary>
/// La forma del cuerpo: uno solo de <c>variantId</c> o <c>newProduct</c> (el error va en <c>variantId</c>) y, si es un producto nuevo,
/// su nombre y su código con las reglas que comparte con el alta del vínculo (<see cref="SupplierProductTargetRules"/>).
/// </summary>
public sealed class LinkPurchaseOrderLineValidator : AbstractValidator<LinkPurchaseOrderLineCommand>
{
    public LinkPurchaseOrderLineValidator()
    {
        RuleFor(command => command.VariantId)
            .Must((command, variantId) => variantId is not null != (command.NewProduct is not null))
            .WithMessage("Exactly one of variantId or newProduct is required.");
        RuleFor(command => command.VariantId).NotEqual(Guid.Empty).When(command => command.VariantId is not null);
        When(
            command => command.NewProduct is not null,
            () => SupplierProductTargetRules.AddTo(this, command => command.NewProduct!.Name, command => command.NewProduct!.Code));
    }
}

/// <summary>
/// Vincula una línea de una orden confirmada por el mayorista con un producto propio, existente o nuevo (se crea en el momento), y
/// guarda ese vínculo para las próximas compras. Las demás líneas por vincular con el mismo producto del proveedor quedan resueltas
/// en la misma operación (<see cref="PurchaseOrder.LinkSupplierProduct"/>).
/// <para>Orden de las guardas: 403 (<c>purchases.order.manage</c> en el tenant activo), 422 de forma, 404 de la orden y de la línea,
/// 422 <c>supplier_not_linked</c> si es externa, 409 <c>invalid_transition</c> si no está <c>Confirmed</c> o la línea está rechazada,
/// fuera de la transacción la línea que ya tiene un producto propio vivo (409 <c>already_linked</c> con ése, o el 412 de versión si
/// pide el mismo) y, ya en la transacción con el vínculo bloqueado (<c>FOR UPDATE</c>): 409 <c>already_linked</c> con el producto que ya
/// hay, <b>después</b> 412 de versión y antes de escribir 422 si la variante no es del tenant y 409 <c>catalog.product.code_taken</c>.
/// El 409 va antes que el 412 porque quien llega con una versión vieja suele ser quien se enteró, por esta respuesta, de que otra
/// persona vinculó.</para>
/// <para>No llama a <see cref="LinkedSupplierGuard"/> ni a <see cref="IWholesaleCatalog.PriceAsync"/>: la orden ya está confirmada y
/// la línea trae el código y el costo. Exigir la relación activa dejaría sin poder recibir una orden cuyo distribuidor se bloqueó.</para>
/// <para>Un vínculo pendiente, o huérfano (su variante propia ya no existe), no responde 409: todavía no hay un producto propio, y se
/// completa con lo que se pide. <b>Dos personas a la vez:</b> la versión de la orden y el índice único del vínculo deciden quién
/// gana; la perdedora se atrapa ya fuera de la transacción y se relee el vínculo.</para>
/// </summary>
public sealed class LinkPurchaseOrderLineHandler(
    IExecutionContext executionContext,
    IClock clock,
    IPurchaseOrderRepository orders,
    ISupplierProductRepository supplierProducts,
    IPurchasesCatalogLookup catalog,
    IPurchasesCatalogWriter catalogWriter,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    OwnProductResolver ownProducts,
    CreatedProductImageCopier imageCopier,
    PurchaseOrderComposer composer,
    IValidator<LinkPurchaseOrderLineCommand> validator)
    : ICommandHandler<LinkPurchaseOrderLineCommand, PurchaseOrderDetailDto>
{
    private static readonly string[] LinesField = ["lines"];

    public async Task<PurchaseOrderDetailDto> HandleAsync(LinkPurchaseOrderLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var order = await orders.GetAsync(command.TenantId, new PurchaseOrderId(command.OrderId), cancellationToken)
            ?? throw PurchasesConflicts.NotFound(command.OrderId);
        var line = order.Lines.FirstOrDefault(candidate => candidate.Id == command.LineId)
            ?? throw PurchasesConflicts.LineNotFound(command.LineId);
        if (!order.IsLinked)
        {
            throw new PurchasesDomainException(PurchasesErrorCodes.SupplierNotLinked, "La orden no es de un proveedor vinculado.");
        }

        if (order.Status != PurchaseOrderStatus.Confirmed || line.ConfirmedQuantity is not > 0m)
        {
            throw PurchasesConflicts.InvalidTransition();
        }

        // Una sola lectura de las variantes propias, que sirve a la guarda de la línea y a LinkAsync.
        var ownVariants = await PurchaseOrderComposer.OwnVariantsAsync(catalog, order, cancellationToken);

        // La línea ya tiene un producto propio vivo: el mismo es un 200 sin cambios; otro, el 409 con el que tiene. Va antes del try:
        // su 412 es de la línea y no una carrera perdida, y la relectura del vínculo lo volvería un 409 con un producto ajeno.
        if (line.VariantId is { } lineVariantId && ownVariants.TryGetValue(lineVariantId, out var lineOwn))
        {
            if (command.VariantId != lineVariantId)
            {
                throw new SupplierProductAlreadyLinkedException(
                    new OwnProductDto(lineOwn.VariantId, lineOwn.Code, lineOwn.Name, Pending: false));
            }

            PurchasesConflicts.EnsureVersion(order, command.ExpectedVersion);
            return await composer.DetailAsync(order, cancellationToken);
        }

        try
        {
            return await LinkAsync(command, order, line, ownVariants, cancellationToken);
        }
        catch (Exception exception) when (exception is RequestConcurrencyException
            or SupplierProductLinkConflictException or OwnCodeTakenException)
        {
            // La transacción ya se deshizo. Si otra persona ya vinculó el producto del proveedor, se responde con lo que quedó.
            await ThrowIfWonByAnotherAsync(command, order, line, cancellationToken);
            throw;
        }
    }

    // Quien ganó la carrera dejó un vínculo vigente: si es otro producto del que se pidió, es el 409 con ese producto; si es el mismo,
    // lo que falló fue la versión de la orden. Sin un vínculo vigente (nadie vinculó, o sólo hay uno pendiente) la falla es la original.
    private async Task ThrowIfWonByAnotherAsync(
        LinkPurchaseOrderLineCommand command, PurchaseOrder order, PurchaseOrderLine line, CancellationToken cancellationToken)
    {
        var winner = (await supplierProducts.FindManyAsync(
            command.TenantId, order.SupplierId, [SupplierVariantOf(line)], cancellationToken)).SingleOrDefault();
        if (winner is null
            || await ownProducts.ResolveAsync(command.TenantId, winner, cancellationToken) is not { Pending: false } own)
        {
            return;
        }

        throw own.VariantId == command.VariantId ? PurchasesConflicts.Stale() : new SupplierProductAlreadyLinkedException(own);
    }

    private async Task<PurchaseOrderDetailDto> LinkAsync(
        LinkPurchaseOrderLineCommand command,
        PurchaseOrder order,
        PurchaseOrderLine line,
        IReadOnlyDictionary<Guid, PurchasesVariantRef> ownVariants,
        CancellationToken cancellationToken)
    {
        var supplierVariantId = SupplierVariantOf(line);
        // Sin confirmar la transacción, liberarla deshace todo: un 409 o un 412 no dejan nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var existing = (await supplierProducts.FindManyForUpdateAsync(
            command.TenantId, order.SupplierId, [supplierVariantId], cancellationToken)).SingleOrDefault();
        var now = clock.UtcNow;
        var ownVariantIds = ownVariants.Keys.ToHashSet();
        var created = false;
        PendingProductImage? image = null;
        var linkChanged = true;
        Guid variantId;
        SupplierProduct link;
        var current = existing is null ? null : await ownProducts.ResolveAsync(command.TenantId, existing, cancellationToken);
        if (current is { Pending: false, VariantId: { } linkedVariantId })
        {
            // El producto del proveedor ya tiene un vínculo vigente: el mismo se aplica a la línea («Usar ese vínculo»); otro es 409.
            if (command.VariantId != linkedVariantId)
            {
                throw new SupplierProductAlreadyLinkedException(current);
            }

            PurchasesConflicts.EnsureVersion(order, command.ExpectedVersion);
            variantId = linkedVariantId;
            link = existing!;
            linkChanged = false;
        }
        else
        {
            // Vínculo pendiente, huérfano o ninguno: se guarda lo que se pide. El 412 va después del 409 y antes de escribir.
            PurchasesConflicts.EnsureVersion(order, command.ExpectedVersion);
            if (command.VariantId is { } chosenId)
            {
                // Una variante de otro tenant (o inexistente) es un error del campo, no un código nuevo ni un 404.
                if (!(await catalog.FindVariantsAsync(command.TenantId, [chosenId], cancellationToken)).ContainsKey(chosenId))
                {
                    throw new ValidationException(
                        [new ValidationFailure(nameof(LinkPurchaseOrderLineCommand.VariantId), "The variant does not exist.")]);
                }

                variantId = chosenId;
            }
            else
            {
                var newProduct = command.NewProduct!;
                var code = newProduct.Code!.Trim();
                await EnsureCodeIsFreeAsync(command.TenantId, code, existing, cancellationToken);
                var entry = await CreateProductAsync(command.TenantId, order, line, newProduct.Name!.Trim(), code, now, cancellationToken);
                variantId = entry.VariantId;
                created = true;
                image = entry.ProductId is { } productId && order.SupplierTenantId is { } supplierTenantId
                    ? new PendingProductImage(command.TenantId, supplierTenantId, supplierVariantId, productId)
                    : null;
            }

            if (existing is null)
            {
                link = SupplierProduct.LinkedTo(command.TenantId, order.SupplierId, supplierVariantId, line.Code, variantId, now);
                supplierProducts.Add(link);
            }
            else
            {
                link = existing;
                link.LinkTo(variantId, now);
            }
        }

        order.LinkSupplierProduct(line.Id, variantId, created, ownVariantIds, now);
        if (linkChanged)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SupplierProductLinked,
                PurchasesAuditActions.Resources.SupplierProduct,
                link.Id.ToString(),
                "success",
                ["supplierId", "supplierVariantId", created ? "newProduct" : "variantId"],
                now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.OrderLineLinked,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            LinesField,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // La foto es un archivo de Storage: se copia después del commit y una falla no cambia la respuesta. Con CancellationToken.None
        // porque el vínculo ya está confirmado: una petición abortada ahora no debe dejar la copia a medias ni terminar en 500.
        if (image is not null)
        {
            await imageCopier.CopyAsync([image], now, CancellationToken.None);
        }

        return await composer.DetailAsync(order, cancellationToken);
    }

    // El código que eligió el propio vínculo pendiente no cuenta como ocupado: es el que se va a crear.
    private async Task EnsureCodeIsFreeAsync(
        Guid tenantId, string code, SupplierProduct? existing, CancellationToken cancellationToken)
    {
        var inCatalog = await catalog.FindExistingCodesAsync(tenantId, [code], cancellationToken);
        var pending = await supplierProducts.FindPendingCodesAsync(tenantId, [code], cancellationToken);
        var ownChoice = existing is { IsPending: true } && string.Equals(existing.NewProductCode, code, StringComparison.Ordinal);
        if (inCatalog.Contains(code) || (pending.Contains(code) && !ownChoice))
        {
            throw new OwnCodeTakenException();
        }
    }

    // Aquí no se busca un código libre: hay una persona que lo corrige. Catalog responde 422 si otro producto lo tomó entre la
    // consulta y el alta; acá es el mismo 409 del campo.
    private async Task<PurchasesCatalogEntry> CreateProductAsync(
        Guid tenantId,
        PurchaseOrder order,
        PurchaseOrderLine line,
        string name,
        string code,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            return await catalogWriter.CreateVariantAsync(
                new PurchasesCatalogDraft(tenantId, code, name, order.Currency, line.ConfirmedUnitCost, now), cancellationToken);
        }
        catch (BuildingBlocks.Domain.DomainException exception) when (exception.Code == PurchasesErrorCodes.OwnCodeTaken)
        {
            throw new OwnCodeTakenException(exception);
        }
    }

    private static Guid SupplierVariantOf(PurchaseOrderLine line) =>
        line.SupplierVariantId ?? throw new InvalidOperationException("A line of a linked order has the supplier variant.");
}
