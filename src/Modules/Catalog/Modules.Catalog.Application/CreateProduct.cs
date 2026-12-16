using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

public sealed record CreateProductCommand(
    Guid TenantId,
    string Name,
    string? Description,
    Guid? TaxRateId,
    Guid? CategoryId,
    IReadOnlyList<Guid>? OptionIds,
    IReadOnlyList<ProductVariantRequest>? Variants,
    IReadOnlyList<Guid>? Gallery,
    bool? VisibleInStore = null,
    ProductKind? Kind = null,
    SalesUnit? SalesUnit = null,
    bool? TracksInventory = null) : ICommand<ProductDto>, IProductWriteCommand;

// Las reglas viven en ProductWriteRules y se incluyen, no se copian: duplicarlas entre este
// validador y el del PUT fue el hallazgo `D` de la revisión de 4 lentes. En el POST el precio de
// cada variante es obligatorio: no hay variante guardada de la cual heredarlo.
public sealed class CreateProductValidator : AbstractValidator<CreateProductCommand>
{
    public CreateProductValidator()
    {
        Include(new ProductWriteRules(pricingRequired: true));
    }
}

public sealed class CreateProductHandler(
    IProductRepository repository,
    ITaxRateRepository taxRateRepository,
    IProductCategoryRepository categoryRepository,
    IOptionDefinitionRepository optionRepository,
    IProductImageLookup imageLookup,
    ICatalogUnitOfWork unitOfWork,
    ICatalogAuditPublisher auditPublisher,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<CreateProductCommand> validator)
    : ICommandHandler<CreateProductCommand, ProductDto>
{
    public async Task<ProductDto> HandleAsync(
        CreateProductCommand command,
        CancellationToken cancellationToken)
    {
        // Autorizar antes de validar, y no al revés. La política del endpoint ya frena a quien
        // le falta el permiso, pero no al que lo tiene para otro tenant: a ése lo rechaza esta
        // revalidación. Validando primero, ese llamador ajeno se lleva el mapa de errores por
        // campo —la forma del contrato— antes de que nadie le diga que no. Lo encontró la
        // revisión de riesgo de CAT-02.
        CatalogAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CatalogPermissions.ProductManage);
        CatalogCostAccess.EnsureCanWrite(executionContext, command.Variants);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // Antes de construir el agregado: la FK garantiza que la tasa exista, no que sea de este
        // tenant. Ver ProductTaxRateResolver.
        var taxRateId = await ProductTaxRateResolver.ResolveAsync(
            taxRateRepository, command.TenantId, command.TaxRateId, cancellationToken);
        var categoryId = await ProductCategoryResolver.ResolveAsync(
            categoryRepository, command.TenantId, command.CategoryId, cancellationToken);

        // CAT-05: cada foto es referencia blanda a Storage, sin FK, así que esta comprobación es
        // la única red. Ver ProductImageResolver.
        var gallery = command.Gallery ?? [];
        await ProductImageResolver.ResolveGalleryAsync(
            imageLookup, command.TenantId, gallery, cancellationToken);

        var optionIds = command.OptionIds ?? [];
        var library = await ProductOptionLibrary.LoadAsync(
            optionRepository, command.TenantId, optionIds, cancellationToken);

        // En el POST no hay nada que proyectar ni heredar: cada variante trae sus valores y su
        // precio (el validador ya exigió el precio).
        var variants = command.Variants!
            .Select(variant => new ProductVariantInput
            {
                Code = variant.Code ?? string.Empty,
                Barcode = variant.Barcode,
                OptionValueIds = variant.OptionValueIds ?? [],
                Pricing = variant.Pricing!.ToDomain(),
                GalleryFileId = variant.GalleryFileId,
                IsActive = variant.IsActive ?? true,
                Costs = variant.Costs?.ToDomainCosts(),
            })
            .ToArray();

        ProductVariantReferences.EnsureValid(null, optionIds, variants, library);
        await ProductVariantReferences.EnsureCodesAvailableAsync(
            repository, command.TenantId, null, variants, cancellationToken);

        var now = clock.UtcNow;
        var product = Product.Create(
            ProductId.New(),
            command.TenantId,
            command.Name,
            new ProductDetails
            {
                Description = command.Description,
                TaxRateId = taxRateId,
                CategoryId = categoryId,
                // Ausentes, el valor de siempre: un cliente que no los conoce crea un producto físico
                // por unidad (spec 2026-11-18 §3.3).
                Kind = command.Kind ?? ProductKind.Physical,
                SalesUnit = command.SalesUnit ?? SalesUnit.Unit
            },
            optionIds,
            variants,
            gallery,
            now,
            // null en el POST es oculto: publicar es una decisión explícita.
            visibleInStore: command.VisibleInStore ?? false,
            // null en el POST es que sí maneja inventario; en un servicio el agregado lo apaga.
            tracksInventory: command.TracksInventory ?? true);

        repository.Add(product);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "catalog.product.created",
            product.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Sin consulta de uso: ninguna línea puede vender una variante que nació en esta petición.
        var dtos = await new[] { product }.ToDtosAsync(
            imageLookup, optionRepository, usageChecker: null, command.TenantId,
            CatalogCostAccess.CanRead(executionContext), cancellationToken);
        return dtos[0];
    }
}
