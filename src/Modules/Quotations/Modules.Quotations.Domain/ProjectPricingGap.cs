using BuildingBlocks.Domain;

namespace Modules.Quotations.Domain;

/// <summary>Qué le falta al precio para dejar la cotización lista para el cliente (la lista «Para dejarla lista» de la pantalla).
/// Vocabulario cerrado que viaja por nombre; un valor nuevo va al final.</summary>
public enum ProjectPricingGapCode
{
    /// <summary>No se eligió la empresa facturadora: sin ella no hay país, IVA ni retenciones.</summary>
    BillingAccountMissing,

    ValidUntilMissing,

    /// <summary>Una fase sin precio (con la fase) o, en la modalidad global, el precio global (sin fase).</summary>
    PriceMissing,

    /// <summary>Ítems sin tipo de servicio y sin tipo por defecto, o un soporte con precio que no tiene con qué facturarse.</summary>
    ServiceTypeMissing,

    /// <summary>Los valores de los ítems de la fase (o de todo el alcance, en la global) no suman su precio.</summary>
    ItemValuesUnbalanced,

    /// <summary>Cobro fijo sin ningún hito.</summary>
    MilestonesMissing,

    /// <summary>El plan de pagos ya no cuadra con el alcance (pasa tras devolver a estimación y cambiarlo): no suma el total sin
    /// opcionales ni soporte, un hito de entrega apunta a una fase que no existe o es opcional, o en cobro por lo ejecutado no es un
    /// solo anticipo. Un solo hueco, sin fase: el detalle por campo ya lo da el guardado del precio.</summary>
    MilestonesInvalid
}

/// <param name="PhaseId">La fase del hueco; <c>null</c> en los de todo el documento y en los ítems sueltos.</param>
/// <param name="Count">Cuántos ítems (o 1 en los demás huecos).</param>
public sealed record ProjectPricingGap(ProjectPricingGapCode Code, Guid? PhaseId, int Count);

/// <summary>
/// «Lista para enviar» con huecos: un 422 de dominio con el código de siempre más <c>missing</c>, la misma lista que el detalle
/// trae en <c>missing[]</c> en <c>Pricing</c> y <c>Ready</c>, con la misma forma que la de <see cref="ProjectPlanScopeIncompleteException"/>.
/// </summary>
public sealed class ProjectPricingIncompleteException : DomainException, IHasProblemExtensions
{
    public ProjectPricingIncompleteException(IReadOnlyList<ProjectPricingGap> gaps)
        : base(
            ProjectErrors.PricingIncomplete,
            "Completa lo que falta del precio antes de dejar la cotización lista para enviar.") =>
        ProblemExtensions = new Dictionary<string, object?>
        {
            ["missing"] = gaps.Select(gap => new ProjectPlanGapView(gap.Code.ToString(), gap.PhaseId, gap.Count)).ToList()
        };

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }
}
