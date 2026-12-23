using FluentValidation;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// El destino de un vínculo con un producto del proveedor: una variante propia ya existente o un producto nuevo. Lo implementan el
/// alta de un vínculo (<see cref="LinkSupplierProductCommand"/>) y el vincular una línea de una orden
/// (<see cref="LinkPurchaseOrderLineCommand"/>), y <see cref="SupplierProductTargetRules"/> lo valida para los dos.
/// </summary>
public interface ISupplierProductTarget
{
    Guid? VariantId { get; }

    NewSupplierProductRequest? NewProduct { get; }
}

/// <summary>
/// Las reglas del destino de un vínculo, que comparten el alta de un vínculo (<see cref="LinkSupplierProductValidator"/>) y el vincular
/// una línea de una orden (<see cref="LinkPurchaseOrderLineValidator"/>): uno solo de <c>variantId</c> o <c>newProduct</c> (el error va
/// en <c>variantId</c>) y, si es un producto nuevo, su nombre y su código. El nombre y el código son texto libre: aunque el dominio los
/// recorte, el validador da el campo del 422 <c>validation.failed</c>. Los topes son los de Catalog, que Compras no ve. Se declaran
/// sobre cada validador (y no con un validador hijo) para que el mapa <c>errors</c> diga <c>newProduct.name</c> y
/// <c>newProduct.code</c>, igual que el cuerpo.
/// </summary>
internal static class SupplierProductTargetRules
{
    public static void AddTo<TCommand>(AbstractValidator<TCommand> validator)
        where TCommand : ISupplierProductTarget
    {
        ArgumentNullException.ThrowIfNull(validator);

        validator.RuleFor(command => command.VariantId)
            .Must((command, variantId) => variantId is not null != (command.NewProduct is not null))
            .WithMessage("Exactly one of variantId or newProduct is required.");
        validator.RuleFor(command => command.VariantId).NotEqual(Guid.Empty).When(command => command.VariantId is not null);
        validator.When(
            command => command.NewProduct is not null,
            () =>
            {
                validator.RuleFor(command => command.NewProduct!.Name)
                    .NotEmpty()
                    .Must(value => value is null || value.Trim().Length <= SupplierProduct.NewProductNameMaxLength)
                    .WithMessage($"The name cannot be longer than {SupplierProduct.NewProductNameMaxLength} characters.");
                validator.RuleFor(command => command.NewProduct!.Code)
                    .NotEmpty()
                    .Must(value => value is null || value.Trim().Length <= SupplierProduct.NewProductCodeMaxLength)
                    .WithMessage($"The code cannot be longer than {SupplierProduct.NewProductCodeMaxLength} characters.");
            });
    }
}
