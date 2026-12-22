using System.Linq.Expressions;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Las reglas del código, el costo y la moneda de un vínculo (tarjeta 615), que comparten el alta de un proveedor externo
/// (<see cref="LinkSupplierProductValidator"/>) y la edición (<see cref="UpdateSupplierProductValidator"/>): el código cabe en su
/// columna, el costo es mayor que 0 y cabe en <c>numeric(14,2)</c> (<see cref="PurchaseOrderWriteRules"/>), y la moneda es una de
/// las del catálogo global. Se declaran sobre cada validador (y no con un validador hijo) para que el mapa <c>errors</c> del 422 diga
/// <c>supplierCode</c>, <c>unitCost</c> y <c>currency</c>, igual que el cuerpo.
/// </summary>
internal static class SupplierProductCostRules
{
    /// <summary>Código y forma del costo y de la moneda cuando vienen. Que vengan o no lo decide quien llama.</summary>
    public static void AddShapeTo<TCommand>(
        AbstractValidator<TCommand> validator,
        Expression<Func<TCommand, string?>> code,
        Expression<Func<TCommand, decimal?>> cost,
        Expression<Func<TCommand, string?>> currency)
    {
        ArgumentNullException.ThrowIfNull(validator);

        validator.RuleFor(code)
            .Must(value => value is null || value.Trim().Length <= SupplierProduct.SupplierCodeMaxLength)
            .WithMessage($"The supplier code cannot be longer than {SupplierProduct.SupplierCodeMaxLength} characters.");
        validator.RuleFor(cost)
            .GreaterThan(0m)
            .PrecisionScale(PurchaseOrderWriteRules.CostPrecision, PurchaseOrderWriteRules.Scale, ignoreTrailingZeros: true);
        validator.RuleFor(currency)
            .Must(value => value is null || Currencies.IsSupported(value))
            .WithMessage("The currency is not supported.");
    }

    /// <summary>El costo y su moneda son obligatorios (un proveedor externo, o uno cuyo costo no sale de una lista).</summary>
    public static void AddRequiredTo<TCommand>(
        AbstractValidator<TCommand> validator,
        Expression<Func<TCommand, decimal?>> cost,
        Expression<Func<TCommand, string?>> currency)
    {
        ArgumentNullException.ThrowIfNull(validator);

        validator.RuleFor(cost).NotNull();
        validator.RuleFor(currency).NotEmpty();
    }

    /// <summary>
    /// La misma exigencia cuando recién se sabe, ya con el vínculo en la mano (la edición: el costo es obligatorio sólo si no sale de
    /// una lista). Lanza el mismo 422 <c>validation.failed</c> con <c>unitCost</c> y <c>currency</c> en <c>errors</c>.
    /// </summary>
    public static void EnsureCostPresent(decimal? unitCost, string? currency)
    {
        List<ValidationFailure> failures = [];
        if (unitCost is null)
        {
            failures.Add(new ValidationFailure("UnitCost", "The unit cost is required."));
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            failures.Add(new ValidationFailure("Currency", "The currency is required."));
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    /// <summary>422 <c>cost_from_wholesaler</c>: el costo de un mayorista vinculado sale de su lista, aunque el valor sea igual.</summary>
    public static PurchasesDomainException CostFromWholesaler() =>
        new(
            PurchasesErrorCodes.SupplierProductCostFromWholesaler,
            "The cost of a wholesaler comes from its list: unitCost and currency cannot be written.");
}
