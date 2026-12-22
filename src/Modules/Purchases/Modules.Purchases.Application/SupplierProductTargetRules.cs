using System.Linq.Expressions;
using FluentValidation;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Las reglas de <c>newProduct.name</c> y <c>newProduct.code</c>, que comparten el alta de un vínculo
/// (<see cref="LinkSupplierProductValidator"/>) y el vincular una línea de una orden (<c>LinkPurchaseOrderLineValidator</c>).
/// El nombre y el código son texto libre: aunque el dominio los recorte, el validador da el campo del 422 <c>validation.failed</c>.
/// Los topes son los de Catalog, que Compras no ve. Se declaran sobre cada validador (y no con un validador hijo) para que el mapa
/// <c>errors</c> diga <c>newProduct.name</c> y <c>newProduct.code</c>, igual que el cuerpo.
/// </summary>
internal static class SupplierProductTargetRules
{
    public static void AddTo<TCommand>(
        AbstractValidator<TCommand> validator,
        Expression<Func<TCommand, string?>> name,
        Expression<Func<TCommand, string?>> code)
    {
        ArgumentNullException.ThrowIfNull(validator);

        validator.RuleFor(name)
            .NotEmpty()
            .Must(value => value is null || value.Trim().Length <= SupplierProduct.NewProductNameMaxLength)
            .WithMessage($"The name cannot be longer than {SupplierProduct.NewProductNameMaxLength} characters.");
        validator.RuleFor(code)
            .NotEmpty()
            .Must(value => value is null || value.Trim().Length <= SupplierProduct.NewProductCodeMaxLength)
            .WithMessage($"The code cannot be longer than {SupplierProduct.NewProductCodeMaxLength} characters.");
    }
}
