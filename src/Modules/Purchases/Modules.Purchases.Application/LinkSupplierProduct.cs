using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// El alta de un vínculo (tarjetas 611 y 615). Plano, para que el mapa <c>errors</c> del 422 diga <c>variantId</c>,
/// <c>newProduct.code</c>, <c>unitCost</c> y <c>currency</c>, como el cuerpo. Dos formas que distingue <c>SupplierVariantId</c>:
/// <b>mayorista</b> (con valor) o <b>externo</b> (ausente).
/// </summary>
public sealed record LinkSupplierProductCommand(
    Guid TenantId,
    Guid SupplierId,
    Guid? SupplierVariantId,
    Guid? VariantId,
    NewSupplierProductRequest? NewProduct,
    string? SupplierCode = null,
    decimal? UnitCost = null,
    string? Currency = null) : ICommand<SupplierProductDto>, ISupplierProductTarget
{
    public static LinkSupplierProductCommand From(Guid tenantId, LinkSupplierProductRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            request.SupplierId,
            request.SupplierVariantId,
            request.VariantId,
            request.NewProduct,
            request.SupplierCode,
            request.UnitCost,
            request.Currency);
    }
}

/// <summary>
/// La forma del cuerpo. <b>Mayorista:</b> los dos ids, y uno solo de <c>variantId</c> o <c>newProduct</c> (el error va en
/// <c>variantId</c>); el código del proveedor sale de su catálogo, así que <c>supplierCode</c> presente es un error de campo. El nombre
/// y el código del producto nuevo llevan validador aunque el dominio los recorte: son texto libre, y el dominio da el código y el
/// validador el campo (422 <c>validation.failed</c> con <c>errors</c>); los topes son los de Catalog, que Compras no ve.
/// <b>Externo:</b> <c>variantId</c> (un producto propio que ya existe), el costo con su moneda, y un código opcional; sin
/// <c>newProduct</c>. Que un mayorista traiga <c>unitCost</c> o <c>currency</c> no es de forma sino de negocio (422
/// <c>cost_from_wholesaler</c>) y lo responde el handler.
/// </summary>
public sealed class LinkSupplierProductValidator : AbstractValidator<LinkSupplierProductCommand>
{
    public LinkSupplierProductValidator()
    {
        RuleFor(command => command.SupplierId).NotEqual(Guid.Empty);
        When(
            command => command.SupplierVariantId is not null,
            () =>
            {
                RuleFor(command => command.SupplierVariantId).NotEqual(Guid.Empty);
                SupplierProductTargetRules.AddTo(this);
                RuleFor(command => command.SupplierCode)
                    .Must(string.IsNullOrWhiteSpace)
                    .WithMessage("The supplier code of a wholesaler comes from its catalog.");
            })
            .Otherwise(() =>
            {
                RuleFor(command => command.VariantId).NotNull().NotEqual(Guid.Empty);
                RuleFor(command => command.NewProduct).Null().WithMessage("A supplier without a catalog cannot create a new product.");
                SupplierProductCostRules.AddShapeTo(this, command => command.SupplierCode, command => command.UnitCost, command => command.Currency);
                SupplierProductCostRules.AddRequiredTo(this, command => command.UnitCost, command => command.Currency);
            });
    }
}

/// <summary>
/// Vincula un producto del proveedor con uno propio. <b>Mayorista</b> (<c>supplierVariantId</c> con valor): con uno propio ya
/// existente o con uno nuevo que se crea cuando el mayorista confirme (nada se crea acá: CA-2). Orden de las guardas: 403
/// (<c>purchases.order.manage</c> en el tenant activo), 422 <c>cost_from_wholesaler</c> (<c>unitCost</c> o <c>currency</c> presentes, aunque
/// el cuerpo traiga otro error de forma), 422 de forma, 404/422/403 del proveedor y del
/// producto del mayorista (<see cref="LinkedSupplierGuard"/> y <see cref="IWholesaleCatalog.PriceAsync"/>), y ya en la transacción con la
/// fila bloqueada (<c>FOR UPDATE</c>): 409 <c>already_linked</c> si hay un vínculo vigente, 422 si la variante no es del tenant y 409
/// <c>catalog.product.code_taken</c> si el código elegido está en uso.
/// <para><b>Externo</b> (tarjeta 615, sin <c>supplierVariantId</c>): 404 <c>suppliers.supplier.not_found</c> si el proveedor no es del
/// tenant, 422 en <c>supplierVariantId</c> si es un mayorista vinculado, y en la transacción —con el candado de la variante— 422 en
/// <c>variantId</c> si no es del tenant y 409 <c>already_linked</c> con su <c>ownProduct</c> si ese proveedor ya tiene un vínculo con ella.</para>
/// <para><b>Dos altas a la vez (CA-3):</b> sin fila que bloquear, las dos insertan y el índice único decide; <c>PurchasesUnitOfWork</c>
/// lo traduce a <see cref="SupplierProductLinkConflictException"/> y acá se atrapa ya fuera de la transacción, se relee el vínculo
/// ganador y se responde el mismo 409 con su <c>ownProduct</c>.</para>
/// <para>Un vínculo huérfano (su variante propia ya no existe) se lee como «sin vincular» y se reutiliza. El primer vínculo de una
/// variante propia queda como preferido (<see cref="SupplierProductPreference"/>). La auditoría va en el mismo guardado.</para>
/// </summary>
public sealed class LinkSupplierProductHandler(
    IExecutionContext executionContext,
    IClock clock,
    IPurchasesSupplierLookup suppliers,
    IWholesaleCatalog wholesaleCatalog,
    IPurchasesCatalogLookup catalog,
    ISupplierProductRepository supplierProducts,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    OwnProductResolver ownProducts,
    OwnCodeSuggester codes,
    SupplierProductPreference preference,
    IValidator<LinkSupplierProductCommand> validator)
    : ICommandHandler<LinkSupplierProductCommand, SupplierProductDto>
{
    public async Task<SupplierProductDto> HandleAsync(LinkSupplierProductCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);

        // El costo de un mayorista sale de su lista, aunque el valor sea igual al de la lista: es cost_from_wholesaler antes que la forma
        // del cuerpo, igual que en el PUT (tarjeta 680).
        if (command.SupplierVariantId is not null && (command.UnitCost is not null || command.Currency is not null))
        {
            throw SupplierProductCostRules.CostFromWholesaler();
        }

        await validator.ValidateAndThrowAsync(command, cancellationToken);

        if (command.SupplierVariantId is not { } supplierVariantId)
        {
            return await HandleExternalAsync(command, cancellationToken);
        }

        var wholesalerTenantId = await LinkedSupplierGuard.RequireAsync(
            suppliers, command.TenantId, command.SupplierId, cancellationToken);
        // Valida la relación activa y que el producto sea visible; de paso da el código del proveedor, que el vínculo guarda de foto.
        var priced = await wholesaleCatalog.PriceAsync(
            command.TenantId, wholesalerTenantId, [supplierVariantId], cancellationToken);
        var supplierCode = priced.Items[supplierVariantId].Code;

        try
        {
            return await LinkAsync(command, supplierVariantId, supplierCode, cancellationToken);
        }
        catch (SupplierProductLinkConflictException conflict)
        {
            // La transacción ya se deshizo. El ganador está confirmado: se relee y se responde como si ya hubiera estado vinculado.
            await ThrowIfWonByAnotherAsync(command, supplierVariantId, cancellationToken);
            throw new SupplierProductLinkConflictException(conflict);
        }
        catch (OwnCodeTakenException)
        {
            // El ganador pudo confirmar entre el candado y la consulta de códigos: su código pendiente es el que acaba de chocar y el
            // 409 correcto es el del vínculo. Si no hay vínculo vigente, el código es de otro producto y vale el 409 del código.
            await ThrowIfWonByAnotherAsync(command, supplierVariantId, cancellationToken);
            throw;
        }
    }

    private async Task ThrowIfWonByAnotherAsync(
        LinkSupplierProductCommand command, Guid supplierVariantId, CancellationToken cancellationToken)
    {
        var winner = (await supplierProducts.FindManyAsync(
            command.TenantId, command.SupplierId, [supplierVariantId], cancellationToken)).SingleOrDefault();
        if (winner is not null && await ownProducts.ResolveAsync(command.TenantId, winner, cancellationToken) is { } own)
        {
            throw new SupplierProductAlreadyLinkedException(own);
        }
    }

    // Sin fila crea una; con una huérfana le cambia el destino: el índice único no admite una segunda.
    private SupplierProduct AddOrRelink(
        SupplierProduct? existing, Func<SupplierProduct> create, Action<SupplierProduct> relink)
    {
        if (existing is null)
        {
            var created = create();
            supplierProducts.Add(created);
            return created;
        }

        relink(existing);
        return existing;
    }

    private async Task<SupplierProductDto> LinkAsync(
        LinkSupplierProductCommand command, Guid supplierVariantId, string supplierCode, CancellationToken cancellationToken)
    {
        // Sin confirmar la transacción, liberarla deshace todo: un 409 no deja nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Tarjeta 690: la variante elegida va antes que la fila del vínculo, el mismo orden de quien la quita o la prefiere (variante →
        // fila). Con un producto nuevo no se toma: la variante todavía no existe, nadie más puede tener su candado.
        if (command.VariantId is { } chosenVariantId)
        {
            await supplierProducts.LockVariantsAsync(command.TenantId, [chosenVariantId], cancellationToken);
        }

        var existing = (await supplierProducts.FindManyForUpdateAsync(
            command.TenantId, command.SupplierId, [supplierVariantId], cancellationToken)).SingleOrDefault();
        if (existing is not null
            && await ownProducts.ResolveAsync(command.TenantId, existing, cancellationToken) is { } current)
        {
            throw new SupplierProductAlreadyLinkedException(current);
        }

        var now = clock.UtcNow;
        SupplierProduct link;
        string changed;
        PurchasesVariantRef? chosen = null;
        if (command.VariantId is { } variantId)
        {
            // Una variante de otro tenant (o inexistente) es un error del campo, no un código nuevo ni un 404.
            if (!(await catalog.FindVariantsAsync(command.TenantId, [variantId], cancellationToken)).TryGetValue(variantId, out chosen))
            {
                throw new ValidationException(
                    [new ValidationFailure(nameof(LinkSupplierProductCommand.VariantId), "The variant does not exist.")]);
            }

            link = AddOrRelink(
                existing,
                () => SupplierProduct.LinkedTo(
                    command.TenantId, command.SupplierId, supplierVariantId, supplierCode, variantId, now),
                row => row.LinkTo(variantId, now));
            changed = "variantId";
        }
        else
        {
            var newProduct = command.NewProduct!;
            var code = newProduct.Code!.Trim();
            if ((await codes.TakenAsync(command.TenantId, [code], except: null, cancellationToken)).Contains(code))
            {
                throw new OwnCodeTakenException();
            }

            link = AddOrRelink(
                existing,
                () => SupplierProduct.ForNewProduct(
                    command.TenantId, command.SupplierId, supplierVariantId, supplierCode, newProduct.Name!, code, now),
                row => row.LinkToNewProduct(newProduct.Name!, code, now));
            changed = "newProduct";
        }

        // Un pendiente no tiene variante y no se marca; uno con variante es el preferido si es el primero de la variante.
        await preference.MarkIfFirstAsync(link, now, cancellationToken);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.SupplierProductLinked,
            PurchasesAuditActions.Resources.SupplierProduct,
            link.Id.ToString(),
            "success",
            ["supplierId", "supplierVariantId", changed],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // La variante elegida se acaba de leer; si la borraron entre el guardado y esta lectura, se responde con lo que se vinculó.
        var own = await ownProducts.ResolveAsync(command.TenantId, link, cancellationToken)
            ?? new OwnProductDto(chosen!.VariantId, chosen.Code, chosen.Name, Pending: false);
        return new SupplierProductDto(link.Id.Value, link.SupplierId, link.SupplierVariantId, own);
    }

    // Tarjeta 615: un proveedor externo no tiene catálogo con qué emparejar, así que el vínculo es la variante propia, el código que se
    // escriba y el costo guardado.
    private async Task<SupplierProductDto> HandleExternalAsync(LinkSupplierProductCommand command, CancellationToken cancellationToken)
    {
        var supplier = await suppliers.FindAsync(command.TenantId, command.SupplierId, cancellationToken)
            ?? throw PurchasesConflicts.SupplierNotFound(command.SupplierId);
        if (supplier.LinkedTenantId is not null)
        {
            // Un mayorista vinculado se vincula por el producto de su catálogo: el campo que falta es ése.
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(LinkSupplierProductCommand.SupplierVariantId), "A wholesaler is linked by the product of its catalog.")]);
        }

        try
        {
            return await LinkExternalAsync(command, cancellationToken);
        }
        catch (SupplierProductLinkConflictException conflict)
        {
            // La transacción ya se deshizo. El ganador está confirmado: se relee por (proveedor, variante) y se responde el mismo 409.
            var variantId = command.VariantId!.Value;
            var winner = (await supplierProducts.ListByVariantsAsync(command.TenantId, [variantId], cancellationToken))
                .FirstOrDefault(link => link.SupplierId == command.SupplierId && link.SupplierVariantId is null);
            if (winner is not null && await ownProducts.ResolveAsync(command.TenantId, winner, cancellationToken) is { } own)
            {
                throw new SupplierProductAlreadyLinkedException(own);
            }

            throw new SupplierProductLinkConflictException(conflict);
        }
    }

    private async Task<SupplierProductDto> LinkExternalAsync(LinkSupplierProductCommand command, CancellationToken cancellationToken)
    {
        var variantId = command.VariantId!.Value;
        // Sin confirmar la transacción, liberarla deshace todo: un 409 o un 422 no dejan nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // El candado de la variante va antes de leer sus vínculos: dos altas a la vez de la misma variante se turnan y la segunda ve a la primera.
        await supplierProducts.LockVariantsAsync(command.TenantId, [variantId], cancellationToken);
        if (!(await catalog.FindVariantsAsync(command.TenantId, [variantId], cancellationToken)).TryGetValue(variantId, out var chosen))
        {
            throw new ValidationException(
                [new ValidationFailure(nameof(LinkSupplierProductCommand.VariantId), "The variant does not exist.")]);
        }

        var existing = (await supplierProducts.ListByVariantsAsync(command.TenantId, [variantId], cancellationToken))
            .FirstOrDefault(link => link.SupplierId == command.SupplierId && link.SupplierVariantId is null);
        var own = new OwnProductDto(chosen.VariantId, chosen.Code, chosen.Name, Pending: false);
        if (existing is not null)
        {
            throw new SupplierProductAlreadyLinkedException(own);
        }

        var now = clock.UtcNow;
        var link = SupplierProduct.ForExternal(
            command.TenantId,
            command.SupplierId,
            variantId,
            command.SupplierCode,
            SupplierCost.From(command.UnitCost!.Value, command.Currency!),
            now);
        supplierProducts.Add(link);
        await preference.MarkIfFirstAsync(link, now, cancellationToken);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.SupplierProductLinked,
            PurchasesAuditActions.Resources.SupplierProduct,
            link.Id.ToString(),
            "success",
            link.SupplierCode is null
                ? ["supplierId", "variantId", "unitCost", "currency"]
                : ["supplierId", "variantId", "supplierCode", "unitCost", "currency"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new SupplierProductDto(link.Id.Value, link.SupplierId, null, own);
    }
}
