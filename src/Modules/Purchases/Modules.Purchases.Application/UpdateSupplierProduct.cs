using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Editar un vínculo (tarjeta 615): el recurso editable completo. <c>SupplierCode</c> ausente o vacío queda nulo; con costo de lista
/// <c>UnitCost</c> y <c>Currency</c> van ausentes o nulos, y con costo guardado van los dos. Plano, para que el mapa <c>errors</c> del
/// 422 diga <c>supplierCode</c>, <c>unitCost</c> y <c>currency</c>, como el cuerpo.
/// </summary>
public sealed record UpdateSupplierProductCommand(
    Guid TenantId, Guid Id, long ExpectedVersion, string? SupplierCode, decimal? UnitCost, string? Currency)
    : ICommand<ProductSuppliersDto>;

/// <summary>
/// La forma del cuerpo (<see cref="SupplierProductCostRules"/>). Que el costo sea obligatorio o esté prohibido depende de si sale de
/// una lista, y eso se sabe con el vínculo y su proveedor en la mano: lo decide el handler.
/// </summary>
public sealed class UpdateSupplierProductValidator : AbstractValidator<UpdateSupplierProductCommand>
{
    public UpdateSupplierProductValidator() =>
        SupplierProductCostRules.AddShapeTo(this, command => command.SupplierCode, command => command.UnitCost, command => command.Currency);
}

/// <summary>
/// Cambia el código, el costo y la moneda de un vínculo y devuelve <b>toda la lista del producto</b> (la pantalla la repinta entera).
/// Orden de las guardas: 403 (<c>purchases.order.manage</c> en el tenant activo), 404 <c>purchases.supplier_product.not_found</c> (un
/// vínculo pendiente o huérfano no pertenece a ningún producto y también es 404), 412 <c>concurrency.conflict</c>, 422 <c>cost_from_wholesaler</c> y 422 de forma. Va en una
/// transacción con la fila bloqueada (<c>FOR UPDATE</c>), así que la versión se compara con la fila que nadie más está cambiando.
/// <para>CA-1: con <b>costo de lista</b> (el vínculo tiene variante del proveedor y su proveedor está hoy vinculado) <c>unitCost</c> o
/// <c>currency</c> presentes son 422 <c>cost_from_wholesaler</c>, aunque el valor sea igual al de la lista; con costo guardado los dos
/// son obligatorios. Sin cambios es 200 sin subir la versión ni auditar. La auditoría (<c>purchases.supplier_product.updated</c>, con los
/// nombres de los campos cambiados) va en el mismo guardado.</para>
/// </summary>
public sealed class UpdateSupplierProductHandler(
    IExecutionContext executionContext,
    IClock clock,
    ISupplierProductRepository supplierProducts,
    IPurchasesSupplierLookup suppliers,
    IPurchasesCatalogLookup catalog,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    ProductSuppliersReader reader,
    IValidator<UpdateSupplierProductCommand> validator)
    : ICommandHandler<UpdateSupplierProductCommand, ProductSuppliersDto>
{
    // La misma regla de «costo y moneda obligatorios» del alta (SupplierProductCostRules.AddRequiredTo). No va en el validador del
    // comando porque que sea obligatorio depende del vínculo leído (con costo de lista no lo es); da el mismo 422 con el mapa errors.
    private static readonly InlineValidator<UpdateSupplierProductCommand> RequiredCost = BuildRequiredCost();

    public async Task<ProductSuppliersDto> HandleAsync(UpdateSupplierProductCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);

        // Sin confirmar la transacción, liberarla deshace todo: un 404, un 412 o un 422 no dejan nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var link = await supplierProducts.FindForUpdateAsync(command.TenantId, new SupplierProductId(command.Id), cancellationToken)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.Id);
        var productId = await ProductOfAsync(command.TenantId, link, cancellationToken)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.Id);
        if (link.Version != command.ExpectedVersion)
        {
            throw PurchasesConflicts.SupplierProductStale();
        }

        var supplier = await suppliers.FindAsync(command.TenantId, link.SupplierId, cancellationToken);
        var costFromList = SupplierProductCostReader.IsListCost(link, supplier);

        // Spec §2.2: con costo de lista, un costo presente es siempre cost_from_wholesaler, antes que la forma del cuerpo.
        if (costFromList && (command.UnitCost is not null || command.Currency is not null))
        {
            throw SupplierProductCostRules.CostFromWholesaler();
        }

        await validator.ValidateAndThrowAsync(command, cancellationToken);

        SupplierCost? cost;
        if (costFromList)
        {
            // Sin costo que reemplazar: el de la fila (que en un mayorista vinculado es nulo) se conserva tal cual.
            cost = link.Cost;
        }
        else
        {
            RequiredCost.ValidateAndThrow(command);
            cost = SupplierCost.From(command.UnitCost!.Value, Currencies.Normalize(command.Currency));
        }

        var before = (link.SupplierCode, link.Cost);
        var now = clock.UtcNow;
        if (link.Edit(command.SupplierCode, cost, now))
        {
            List<string> changed = [];
            if (!string.Equals(before.SupplierCode, link.SupplierCode, StringComparison.Ordinal))
            {
                changed.Add("supplierCode");
            }

            if (before.Cost?.UnitCost != link.Cost?.UnitCost)
            {
                changed.Add("unitCost");
            }

            if (!string.Equals(before.Cost?.Currency, link.Cost?.Currency, StringComparison.Ordinal))
            {
                changed.Add("currency");
            }

            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SupplierProductUpdated,
                PurchasesAuditActions.Resources.SupplierProduct,
                link.Id.ToString(),
                "success",
                changed,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return await reader.ReadAsync(command.TenantId, productId, cancellationToken)
            ?? throw PurchasesConflicts.ProductNotFound(productId);
    }

    private static InlineValidator<UpdateSupplierProductCommand> BuildRequiredCost()
    {
        var required = new InlineValidator<UpdateSupplierProductCommand>();
        SupplierProductCostRules.AddRequiredTo(required, command => command.UnitCost, command => command.Currency);
        return required;
    }

    // El producto de la variante propia del vínculo, o nulo si es pendiente (sin variante) o huérfano (su variante ya no existe).
    private async Task<Guid?> ProductOfAsync(Guid tenantId, SupplierProduct link, CancellationToken cancellationToken)
    {
        if (link.VariantId is not { } variantId)
        {
            return null;
        }

        return (await catalog.FindVariantsAsync(tenantId, [variantId], cancellationToken)).TryGetValue(variantId, out var variant)
            ? variant.ProductId
            : null;
    }
}
