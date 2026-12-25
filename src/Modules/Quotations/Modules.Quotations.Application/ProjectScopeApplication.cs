using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>El tope de los precios del alcance al volver a redondearlos (spec 2026-11-26 §6.3).</summary>
internal static class ProjectScopeApplication
{
    /// <summary>El validador ya frena lo escrito por encima del tope; redondear puede subir un precio que cabía justo,
    /// al guardar el bloque o al aplicar la regla vigente a los precios guardados.</summary>
    public static void EnsurePricesFit(ProjectScope rounded)
    {
        const string message = "El precio redondeado pasa del máximo que admite el documento.";
        var failures = new List<ValidationFailure>();
        if (rounded.GlobalPrice > ProjectScopeLimits.MaxPrice)
        {
            failures.Add(new ValidationFailure("Project.GlobalPrice", message));
        }

        for (var index = 0; index < rounded.Phases.Count; index++)
        {
            if (rounded.Phases[index].Price > ProjectScopeLimits.MaxPrice)
            {
                failures.Add(new ValidationFailure($"Project.Phases[{index}].Price", message));
            }
        }

        if (failures.Count == 0 && rounded.Phases.Sum(phase => phase.Price ?? 0m) > ProjectScopeLimits.MaxPrice)
        {
            failures.Add(new ValidationFailure("Project.Phases", message));
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }
}
