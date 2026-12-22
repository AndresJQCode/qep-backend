using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que se puede hacer con un cobro. Viaja por nombre: el frontend tiene el diccionario.</summary>
public enum ProjectChargeAction
{
    Void,
    Charge,
}

/// <summary>
/// El cobro tal como la pestaña Cobros lo dibuja, compartido por marcar, anular y leer el plan (calco de <see cref="TimeEntryListComposer"/>):
/// una consulta de los cobros del proyecto y <b>una</b> llamada a <c>FindNamesAsync</c> con quienes marcaron, sin una consulta por fila.
/// </summary>
public sealed class ProjectChargeComposer(IProjectChargeRepository charges, IProjectsMemberDirectory members)
{
    /// <summary>El cobro <paramref name="chargeId"/> ya guardado, con su nombre y sus acciones permitidas.</summary>
    public async Task<ProjectChargeDto> ComposeOneAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var all = await charges.ListByProjectAsync(tenantId, projectId, cancellationToken);
        var charge = all.Single(candidate => candidate.Id == chargeId);
        var names = await members.FindNamesAsync(
            tenantId, charge.CreatedByMemberId is { } member ? [member] : [], cancellationToken);
        return ToDto(charge, names);
    }

    private static ProjectChargeDto ToDto(ProjectCharge charge, IReadOnlyDictionary<Guid, string> names) =>
        new(
            charge.Id,
            charge.Number,
            charge.Kind.ToString(),
            charge.Status.ToString(),
            charge.Concept,
            charge.Base,
            charge.TaxableBase,
            charge.ExemptBase,
            charge.TaxAmount,
            charge.Total,
            charge.MilestoneId,
            null,
            null,
            null,
            null,
            charge.VoidReason,
            charge.VoidedAt,
            charge.CreatedAt,
            charge.CreatedByMemberId is { } member ? names.GetValueOrDefault(member) ?? ProjectBoardComposer.NoName : null,
            ActionsOf(charge),
            charge.Version);

    private static IReadOnlyList<string> ActionsOf(ProjectCharge charge) =>
        charge.Status == ProjectChargeStatus.Confirmed ? [nameof(ProjectChargeAction.Void)] : [];
}
