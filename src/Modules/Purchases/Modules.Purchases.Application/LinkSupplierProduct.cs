using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// El alta de un vínculo (tarjeta 611). Plano, para que el mapa <c>errors</c> del 422 diga <c>variantId</c> y
/// <c>newProduct.code</c>, como el cuerpo.
/// </summary>
public sealed record LinkSupplierProductCommand(
    Guid TenantId,
    Guid SupplierId,
    Guid SupplierVariantId,
    Guid? VariantId,
    NewSupplierProductRequest? NewProduct) : ICommand<SupplierProductDto>
{
    public static LinkSupplierProductCommand From(Guid tenantId, LinkSupplierProductRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.SupplierId, request.SupplierVariantId, request.VariantId, request.NewProduct);
    }
}

/// <summary>
/// La forma del cuerpo: los dos ids, y uno solo de <c>variantId</c> o <c>newProduct</c> (el error va en <c>variantId</c>). El nombre y
/// el código del producto nuevo llevan validador aunque el dominio los recorte: son texto libre, y el dominio da el código y el
/// validador el campo (422 <c>validation.failed</c> con <c>errors</c>). Los topes son los de Catalog, que Compras no ve.
/// </summary>
public sealed class LinkSupplierProductValidator : AbstractValidator<LinkSupplierProductCommand>
{
    public LinkSupplierProductValidator()
    {
        RuleFor(command => command.SupplierId).NotEqual(Guid.Empty);
        RuleFor(command => command.SupplierVariantId).NotEqual(Guid.Empty);
        RuleFor(command => command.VariantId)
            .Must((command, variantId) => variantId is not null != (command.NewProduct is not null))
            .WithMessage("Exactly one of variantId or newProduct is required.");
        RuleFor(command => command.VariantId).NotEqual(Guid.Empty).When(command => command.VariantId is not null);
        When(command => command.NewProduct is not null, () =>
        {
            RuleFor(command => command.NewProduct!.Name)
                .NotEmpty()
                .Must(name => name is null || name.Trim().Length <= SupplierProduct.NewProductNameMaxLength)
                .WithMessage($"The name cannot be longer than {SupplierProduct.NewProductNameMaxLength} characters.");
            RuleFor(command => command.NewProduct!.Code)
                .NotEmpty()
                .Must(code => code is null || code.Trim().Length <= SupplierProduct.NewProductCodeMaxLength)
                .WithMessage($"The code cannot be longer than {SupplierProduct.NewProductCodeMaxLength} characters.");
        });
    }
}

/// <summary>
/// Vincula un producto del mayorista con uno propio ya existente o con uno nuevo que se crea cuando el mayorista confirme (nada se
/// crea acá: CA-2). Orden de las guardas: 403 (<c>purchases.order.manage</c> en el tenant activo), 422 de forma, 404/422/403 del
/// proveedor y del producto del mayorista (<see cref="LinkedSupplierGuard"/> y <see cref="IWholesaleCatalog.PriceAsync"/>), y ya en
/// la transacción con la fila bloqueada (<c>FOR UPDATE</c>): 409 <c>already_linked</c> si hay un vínculo vigente, 422 si la variante
/// no es del tenant y 409 <c>catalog.product.code_taken</c> si el código elegido está en uso.
/// <para><b>Dos altas a la vez (CA-3):</b> sin fila que bloquear, las dos insertan y el índice único decide; <c>PurchasesUnitOfWork</c>
/// lo traduce a <see cref="SupplierProductLinkConflictException"/> y acá se atrapa ya fuera de la transacción, se relee el vínculo
/// ganador y se responde el mismo 409 con su <c>ownProduct</c>.</para>
/// <para>Un vínculo huérfano (su variante propia ya no existe) se lee como «sin vincular» y se reutiliza. La auditoría va en el mismo
/// guardado.</para>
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
    IValidator<LinkSupplierProductCommand> validator)
    : ICommandHandler<LinkSupplierProductCommand, SupplierProductDto>
{
    public async Task<SupplierProductDto> HandleAsync(LinkSupplierProductCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var wholesalerTenantId = await LinkedSupplierGuard.RequireAsync(
            suppliers, command.TenantId, command.SupplierId, cancellationToken);
        // Valida la relación activa y que el producto sea visible; de paso da el código del proveedor, que el vínculo guarda de foto.
        var priced = await wholesaleCatalog.PriceAsync(
            command.TenantId, wholesalerTenantId, [command.SupplierVariantId], cancellationToken);
        var supplierCode = priced.Items[command.SupplierVariantId].Code;

        try
        {
            return await LinkAsync(command, supplierCode, cancellationToken);
        }
        catch (SupplierProductLinkConflictException conflict)
        {
            // La transacción ya se deshizo. El ganador está confirmado: se relee y se responde como si ya hubiera estado vinculado.
            await ThrowIfWonByAnotherAsync(command, cancellationToken);
            throw new SupplierProductLinkConflictException(conflict);
        }
        catch (OwnCodeTakenException)
        {
            // El ganador pudo confirmar entre el candado y la consulta de códigos: su código pendiente es el que acaba de chocar y el
            // 409 correcto es el del vínculo. Si no hay vínculo vigente, el código es de otro producto y vale el 409 del código.
            await ThrowIfWonByAnotherAsync(command, cancellationToken);
            throw;
        }
    }

    private async Task ThrowIfWonByAnotherAsync(LinkSupplierProductCommand command, CancellationToken cancellationToken)
    {
        var winner = (await supplierProducts.FindManyAsync(
            command.TenantId, command.SupplierId, [command.SupplierVariantId], cancellationToken)).SingleOrDefault();
        if (winner is not null && await ownProducts.ResolveAsync(command.TenantId, winner, cancellationToken) is { } own)
        {
            throw new SupplierProductAlreadyLinkedException(own);
        }
    }

    // Without a row it creates one; with an orphan it changes its target: the unique index does not allow a second row.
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
        LinkSupplierProductCommand command, string supplierCode, CancellationToken cancellationToken)
    {
        // Sin confirmar la transacción, liberarla deshace todo: un 409 no deja nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var existing = (await supplierProducts.FindManyForUpdateAsync(
            command.TenantId, command.SupplierId, [command.SupplierVariantId], cancellationToken)).SingleOrDefault();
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
                    command.TenantId, command.SupplierId, command.SupplierVariantId, supplierCode, variantId, now),
                row => row.LinkTo(variantId, now));
            changed = "variantId";
        }
        else
        {
            var newProduct = command.NewProduct!;
            var code = newProduct.Code!.Trim();
            if ((await codes.TakenAsync(command.TenantId, [code], cancellationToken)).Contains(code))
            {
                throw new OwnCodeTakenException();
            }

            link = AddOrRelink(
                existing,
                () => SupplierProduct.ForNewProduct(
                    command.TenantId, command.SupplierId, command.SupplierVariantId, supplierCode, newProduct.Name!, code, now),
                row => row.LinkToNewProduct(newProduct.Name!, code, now));
            changed = "newProduct";
        }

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
}
