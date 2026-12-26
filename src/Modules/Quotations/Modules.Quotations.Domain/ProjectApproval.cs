namespace Modules.Quotations.Domain;

/// <summary>
/// Por dónde dijo que sí el cliente. <see cref="Link"/> es la aprobación del cliente por enlace (rebanada 6): la rebanada de la
/// aprobación a mano no la escribe, pero tiene que poder leerla, porque un valor de enum desconocido dentro del <c>jsonb</c> rompe
/// la lectura de toda la cotización (mismo patrón «el lector sale antes que el escritor» de <see cref="QuotationStatus.Approved"/>).
/// Se guarda y viaja por nombre.
/// </summary>
public enum ProjectApprovalChannel
{
    Link,
    Phone,
    Meeting,
    WhatsApp,
    Email,
    Other
}

/// <summary>
/// Un hito del plan de pagos congelado al aprobar: su definición (<paramref name="Id"/>, nombre, disparador, fase, fecha, unidad y
/// monto, tal como los dejó el líder) y lo que cobra (<paramref name="Base"/> partida en <paramref name="TaxableBase"/> y
/// <paramref name="ExemptBase"/>, y el IVA). El hito de una fase opcional aceptada lleva el id de esa fase,
/// <see cref="ProjectMilestoneTrigger.PhaseDelivery"/> y <see cref="ProjectMilestoneUnit.Amount"/> por su base. <paramref name="TaxedBases"/>
/// es la base de cada tasa gravada (tarjeta 731); <c>null</c> en una aprobación anterior a ese cambio, que no se rellena.
/// </summary>
public sealed record ProjectApprovedMilestone(
    Guid Id,
    string Name,
    ProjectMilestoneTrigger Trigger,
    Guid? PhaseId,
    DateOnly? Date,
    ProjectMilestoneUnit Unit,
    decimal Amount,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount,
    IReadOnlyList<ProjectRateBase>? TaxedBases)
{
    public bool Equals(ProjectApprovedMilestone? other) =>
        other is not null
        && Id == other.Id
        && Name == other.Name
        && Trigger == other.Trigger
        && PhaseId == other.PhaseId
        && Date == other.Date
        && Unit == other.Unit
        && Amount == other.Amount
        && Base == other.Base
        && TaxableBase == other.TaxableBase
        && ExemptBase == other.ExemptBase
        && TaxAmount == other.TaxAmount
        && ProjectMilestoneAmount.SameBases(TaxedBases, other.TaxedBases);

    public override int GetHashCode() => HashCode.Combine(Id, Base, TaxableBase, ExemptBase, TaxAmount, TaxedBases?.Count);
}

/// <summary>
/// La aprobación de una cotización de proyecto con plan (spec 2026-12-15 de aprobación): cuándo dijo que sí el cliente, por dónde,
/// quién lo registró (<c>null</c> sólo en la aprobación por enlace), las fases opcionales que aceptó y la foto de lo que se cobra:
/// los hitos y el soporte con sus montos congelados. Es una foto <c>jsonb</c> en su propia columna, <c>project_approval</c>, que sólo
/// escribe el agregado: va aparte de <c>project_plan</c> porque un pod anterior que reescriba el plan (reasignar al estimador) no
/// puede perderla. La igualdad es por valor de sus listas, como <see cref="ProjectPricing"/>.
/// </summary>
public sealed record ProjectApproval(
    DateOnly ApprovedOn,
    ProjectApprovalChannel Channel,
    Guid? RecordedBy,
    DateTimeOffset ApprovedAt,
    IReadOnlyList<Guid> AcceptedOptionalPhaseIds,
    IReadOnlyList<ProjectApprovedMilestone> Milestones,
    ProjectMilestoneAmount? Support)
{
    public bool Equals(ProjectApproval? other) =>
        other is not null
        && ApprovedOn == other.ApprovedOn
        && Channel == other.Channel
        && RecordedBy == other.RecordedBy
        && ApprovedAt == other.ApprovedAt
        && Support == other.Support
        && AcceptedOptionalPhaseIds.SequenceEqual(other.AcceptedOptionalPhaseIds)
        && Milestones.SequenceEqual(other.Milestones);

    public override int GetHashCode() =>
        HashCode.Combine(ApprovedOn, Channel, RecordedBy, ApprovedAt, AcceptedOptionalPhaseIds.Count, Milestones.Count);
}
