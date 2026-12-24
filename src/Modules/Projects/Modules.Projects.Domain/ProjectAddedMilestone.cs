namespace Modules.Projects.Domain;

/// <summary>Cómo se sumó el hito de una fase opcional al plan de pagos (spec 2026-12-23, tarjeta 670). Viaja por nombre.</summary>
public enum OptionalPhasePaymentPlan
{
    /// <summary>Los porcentajes que se muestran se recalculan sobre los montos; ningún monto cambia.</summary>
    RecalculatePercentages,

    /// <summary>El hito entra como un monto fijo y no tiene porcentaje.</summary>
    FixedAmount,
}

/// <summary>
/// El hito que nace al agregar después una fase opcional que el cliente no aceptó al aprobar (spec 2026-12-23, tarjeta 670). Sus montos quedan
/// congelados al agregar la fase y no se vuelven a calcular. Vive fuera del agregado <see cref="Project"/>, como
/// <see cref="ProjectAdvanceWaiver"/>: el proyecto y su alcance no tienen dónde guardar dinero. Su id es propio, no el de la fase: un id de hito
/// aprobado puede coincidir con el de una fase. Se cobra con la entrega de la fase y a mano (<c>PhaseDelivery</c>, sin fecha): no se guarda, es el
/// mismo para todos.
/// </summary>
public sealed class ProjectAddedMilestone
{
    /// <summary>El tope del concepto de un cobro: el nombre del hito es el concepto del suyo.</summary>
    public const int NameMaxLength = ProjectCharge.ConceptMaxLength;

    private ProjectAddedMilestone()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid PhaseId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public OptionalPhasePaymentPlan PaymentPlan { get; private set; }

    public decimal Base { get; private set; }

    public decimal TaxableBase { get; private set; }

    public decimal ExemptBase { get; private set; }

    public decimal TaxAmount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static ProjectAddedMilestone Create(
        Guid tenantId,
        Guid projectId,
        Guid phaseId,
        string name,
        OptionalPhasePaymentPlan paymentPlan,
        ProjectChargeAmounts amounts,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, NameMaxLength, nameof(name));
        ArgumentNullException.ThrowIfNull(amounts);
        if (amounts.Base < 0m || amounts.TaxableBase < 0m || amounts.ExemptBase < 0m || amounts.TaxAmount < 0m)
        {
            throw new ArgumentException("A milestone amount cannot be negative.", nameof(amounts));
        }

        if (amounts.Base != amounts.TaxableBase + amounts.ExemptBase)
        {
            throw new ArgumentException("The base must be the taxable plus the exempt base.", nameof(amounts));
        }

        return new ProjectAddedMilestone
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            PhaseId = phaseId,
            Name = name,
            PaymentPlan = paymentPlan,
            Base = amounts.Base,
            TaxableBase = amounts.TaxableBase,
            ExemptBase = amounts.ExemptBase,
            TaxAmount = amounts.TaxAmount,
            CreatedAt = now,
        };
    }
}
