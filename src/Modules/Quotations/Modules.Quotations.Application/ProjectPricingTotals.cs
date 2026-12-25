using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Los totales del precio de un plan, antes de IVA salvo el IVA mismo.</summary>
internal sealed record ProjectTotalsFacts(
    decimal Base, decimal TaxableBase, decimal Tax, decimal TotalWithOptional);

/// <summary>
/// Los totales del precio de una cotización con plan, sacados del plan y no de las líneas guardadas (el alcance puede haber cambiado
/// tras devolver a estimación y las líneas esperan a «lista»): la base es la de las líneas que arma <see cref="ProjectPlanLines"/>
/// (fases no opcionales y soporte), el IVA es el de esas líneas con la tasa efectiva del documento, y con opcionales suma el valor de
/// todas las fases opcionales, aceptadas o no. Lo comparten el detalle del líder, la vista del cliente y la fila de la lista: una sola cuenta.
/// </summary>
internal static class ProjectPricingTotals
{
    /// <summary>El total de una cotización con plan, el único que leen el detalle, la vista del cliente y la fila de la lista: el del
    /// plan y, en una aprobada, el de lo que congeló al aprobar.</summary>
    public static ProjectTotalsFacts Of(Quotation quotation)
    {
        var plan = quotation.ProjectPlan
            ?? throw new InvalidOperationException("Only a quotation with a project plan has project totals.");
        var totals = Of(plan, quotation.ProjectPricing, quotation.ChargesVat && quotation.ItemizesTax);
        return quotation.ProjectApproval is null
            ? totals
            : ProjectClientViews.FrozenTotals(totals, quotation.AllocateProjectMilestones());
    }

    public static ProjectTotalsFacts Of(ProjectPlan plan, ProjectPricing? pricing, bool itemizesVat)
    {
        if (pricing is null)
        {
            return new ProjectTotalsFacts(0m, 0m, 0m, 0m);
        }

        var lines = ProjectPlanLines.Build(plan, pricing, new HashSet<Guid>());
        var baseTotal = lines.Sum(line => line.Base);
        var taxable = lines.Where(line => itemizesVat && line.TaxPercentage > 0).Sum(line => line.Base);
        var tax = ProjectPlanLines.DocumentTax(lines, itemizesVat);
        var optional = plan.Scope.Phases
            .Where(phase => phase.Optional)
            .SelectMany(phase => phase.Items)
            .Sum(item => item.Value ?? 0m);
        return new ProjectTotalsFacts(baseTotal, taxable, tax, baseTotal + optional);
    }
}
