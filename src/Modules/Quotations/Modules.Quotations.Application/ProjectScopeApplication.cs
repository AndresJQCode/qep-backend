using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Baja el bloque <c>project</c> de un cuerpo a la cotización (spec 2026-11-26 §6.3 y §6.5). Lo usan el alta, el
/// guardado y sus vistas previas, por <see cref="QuotationEditsApplication"/>, así que las cuatro aplican las mismas
/// reglas de moneda y de servicio. Corre <b>después</b> de <c>Quotation.UpdateDetails</c>, cuando la moneda en la que
/// queda el documento ya se conoce.
/// </summary>
internal static class ProjectScopeApplication
{
    /// <summary>El 422 de mandar líneas a mano en un proyecto.</summary>
    public static QuotationsDomainException ManualLinesRejected() => new(
        ProjectErrors.ItemsNotAllowed,
        "En una cotización de proyecto no agregas ni cambias productos a mano: la línea sale del alcance.");

    /// <summary>La guarda de las rutas de líneas: va antes de leer el catálogo.</summary>
    public static void EnsureManualLines(Quotation quotation)
    {
        if (quotation.Kind == QuotationKind.Project)
        {
            throw ManualLinesRejected();
        }
    }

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
