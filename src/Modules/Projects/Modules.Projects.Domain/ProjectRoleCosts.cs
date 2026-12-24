namespace Modules.Projects.Domain;

/// <summary>
/// El costo de un rol que rige en una fecha (spec 2026-12-23, tarjeta 672): el de <see cref="ProjectRoleCost.EffectiveFrom"/> más reciente que no
/// pasa de ella, en esa moneda. Nunca convierte ni toma el de otra moneda. Es el único sitio de la regla.
/// </summary>
public sealed class ProjectRoleCosts(IEnumerable<ProjectRoleCost> costs)
{
    private readonly ILookup<(Guid RoleId, string Currency), ProjectRoleCost> _costs =
        costs.ToLookup(cost => (cost.RoleId, cost.Currency));

    /// <summary><c>null</c>: el rol no tiene costo en esa moneda en esa fecha. 0 es un costo.</summary>
    public ProjectRoleCost? InForce(Guid roleId, string currency, DateOnly on) =>
        _costs[(roleId, currency)]
            .Where(cost => cost.EffectiveFrom <= on)
            .MaxBy(cost => cost.EffectiveFrom);
}
