using System.Text.Json.Serialization;
using BuildingBlocks.Domain.Catalog;

namespace Modules.Quotations.Domain;

/// <summary>Cómo se precia un proyecto: un precio por todo, o uno por fase (spec 2026-11-26 §6.3).</summary>
public enum ProjectPricingMode
{
    Global,
    PerPhase
}

/// <summary>Cómo se cobra el proyecto (spec 2026-12-15 de precio): un plan de pagos acordado de antemano, o lo ejecutado cada
/// mes. Se guarda y viaja por nombre.</summary>
public enum ProjectBillingMode
{
    Fixed,
    Executed
}

/// <summary>Cuándo se cobra un hito. <see cref="PhaseDelivery"/> lleva la fase y <see cref="Date"/> la fecha.</summary>
public enum ProjectMilestoneTrigger
{
    Approval,
    PhaseDelivery,
    Closing,
    Date
}

/// <summary>Si el monto de un hito es un porcentaje (con dos decimales) del total antes de IVA, o un valor.</summary>
public enum ProjectMilestoneUnit
{
    Percent,
    Amount
}

/// <summary>
/// Un hito del plan de pagos: un cobro acordado de un proyecto. <paramref name="Id"/> lo genera la pantalla y no cambia entre
/// guardados; <paramref name="PhaseId"/> sólo vale con <see cref="ProjectMilestoneTrigger.PhaseDelivery"/> y
/// <paramref name="Date"/> con <see cref="ProjectMilestoneTrigger.Date"/>.
/// </summary>
public sealed record ProjectMilestone(
    Guid Id,
    string Name,
    ProjectMilestoneTrigger Trigger,
    Guid? PhaseId,
    DateOnly? Date,
    ProjectMilestoneUnit Unit,
    decimal Amount);

/// <summary>La tarifa de un rol congelada al guardar el precio: la cotización no se mueve cuando la configuración cambia.</summary>
public sealed record ProjectRoleRate(Guid RoleId, string Name, decimal HourlyRate);

/// <summary>
/// Lo que el catálogo decía de un tipo de servicio al guardar el precio: la variante que se factura, su tasa de IVA y su
/// naturaleza. Se congela al guardar: un tipo archivado después no bloquea el documento.
/// </summary>
public sealed record ProjectServiceTypeSnapshot(
    Guid Id,
    string Name,
    Guid VariantId,
    Guid ProductId,
    int TaxPercentage,
    ProductKind Kind,
    SalesUnit SalesUnit);

/// <summary>El soporte posterior del proyecto: los días y, si tiene valor, su precio antes de IVA con el tipo que lo factura
/// (nulo toma el tipo por defecto). No es el módulo <c>support</c>.</summary>
public sealed record ProjectSupport(int Days, decimal? Price, Guid? ServiceTypeId);

/// <summary>Qué muestra al cliente la vista que se envía: el precio de cada fase, las horas y la duración (apagada por defecto; una
/// vista guardada antes de que existiera se lee apagada).</summary>
public sealed record ProjectClientViewSettings(bool ShowPhasePrices, bool ShowHours, bool ShowSchedule = false)
{
    public static ProjectClientViewSettings Default { get; } = new(ShowPhasePrices: true, ShowHours: false);
}

/// <summary>Los topes del precio del líder. <see cref="MaxHourlyRate"/> repite <c>ProjectRole.MaxHourlyRate</c> (Projects), porque
/// la tarifa se congela aquí; los amarra una prueba de paridad.</summary>
public static class ProjectPricingLimits
{
    /// <summary>El mayor precio que cabe en las columnas <c>numeric(14,2)</c> de la línea y los totales.</summary>
    public const decimal MaxPrice = DocumentAmountLimits.MaxAmount;

    public const decimal MaxHourlyRate = 999_999_999_999.99m;

    public const int Milestones = 30;

    public const int MilestoneNameMaxLength = 120;

    public const int MaxSupportDays = 3650;

    /// <summary>El día del mes en que se corta el cobro por horas (tarjeta 637): del 1 al 28, para que exista en todos los meses.</summary>
    public const int MinCutDay = 1;

    public const int MaxCutDay = 28;

    /// <summary>Cuánto puede diferir la suma de los hitos del total, en por ciento del total por cada hito de porcentaje: el
    /// último absorbe la diferencia.</summary>
    public const decimal PercentTolerancePerMilestone = 0.01m;
}

/// <summary>
/// El precio que le pone el líder a una cotización de proyecto con plan (spec 2026-12-15 de precio, D-1): modalidad, forma de
/// cobro, tarifas y tipos de servicio congelados, soporte, plan de pagos y vista del cliente. Es una foto <c>jsonb</c> en su propia
/// columna, <c>project_plan_pricing</c>, que sólo escribe el agregado. Los precios de fase y los valores de ítem viven donde ya
/// estaban, en el alcance del plan. La igualdad es por valor de sus listas, como <see cref="ProjectPlanScope"/>.
/// <paramref name="CutDay"/> es el corte (tarjeta 637): el día del mes (1 a 28) en que las horas sin cobrar pasan a un cobro; nulo
/// es el último día del mes, y sólo vale con <see cref="ProjectBillingMode.Executed"/>. <paramref name="AdvanceRequired"/> es si el
/// trabajo espera el anticipo (un hito que se cobra al aprobar). Son opcionales y van al final: una foto guardada antes no trae
/// esas claves y se lee sin corte y sin exigir el anticipo.
/// </summary>
public sealed record ProjectPricing(
    ProjectPricingMode Mode,
    decimal? GlobalPrice,
    Guid? DefaultServiceTypeId,
    ProjectBillingMode BillingMode,
    IReadOnlyList<ProjectRoleRate> Rates,
    IReadOnlyList<ProjectServiceTypeSnapshot> ServiceTypes,
    ProjectSupport Support,
    IReadOnlyList<ProjectMilestone> Milestones,
    ProjectClientViewSettings ClientView,
    int? CutDay = null,
    bool AdvanceRequired = false)
{
    /// <summary>Con lo que nace el precio cuando lo primero que se escribe es la vista del cliente: nada acordado todavía.</summary>
    public static ProjectPricing Initial { get; } = new(
        ProjectPricingMode.PerPhase,
        null,
        null,
        ProjectBillingMode.Fixed,
        [],
        [],
        new ProjectSupport(0, null, null),
        [],
        ProjectClientViewSettings.Default);

    /// <summary>
    /// Tarjeta 554: la vista del cliente oculta el precio de cada fase. Sólo ocurre con precio por fase: en
    /// <see cref="ProjectPricingMode.Global"/> la fase no tiene precio que ocultar y el único es el global. Con una variante por fase,
    /// la tabla de líneas del PDF dejaría deducir ese precio, así que el PDF no la imprime. Esta es la mitad de la regla que sale del precio; la regla del PDF entera, con el plan, es
    /// <see cref="Quotation.PdfHidesItems"/>. No se guarda.
    /// </summary>
    [JsonIgnore]
    public bool HidesPhasePrices => Mode == ProjectPricingMode.PerPhase && !ClientView.ShowPhasePrices;

    public bool Equals(ProjectPricing? other) =>
        other is not null
        && Mode == other.Mode
        && GlobalPrice == other.GlobalPrice
        && DefaultServiceTypeId == other.DefaultServiceTypeId
        && BillingMode == other.BillingMode
        && Support == other.Support
        && ClientView == other.ClientView
        && CutDay == other.CutDay
        && AdvanceRequired == other.AdvanceRequired
        && Rates.SequenceEqual(other.Rates)
        && ServiceTypes.SequenceEqual(other.ServiceTypes)
        && Milestones.SequenceEqual(other.Milestones);

    public override int GetHashCode()
    {
        // HashCode.Combine llega a 8 argumentos: el corte y el anticipo entran con Add (tarjeta 637).
        var hash = new HashCode();
        hash.Add(Mode);
        hash.Add(GlobalPrice);
        hash.Add(DefaultServiceTypeId);
        hash.Add(BillingMode);
        hash.Add(Support);
        hash.Add(Rates.Count);
        hash.Add(Milestones.Count);
        hash.Add(CutDay);
        hash.Add(AdvanceRequired);
        return hash.ToHashCode();
    }
}

/// <summary>El precio de una fase tal como lo manda el líder: si es opcional y cuánto vale (nulo en <see cref="ProjectPricingMode.Global"/>).</summary>
public sealed record ProjectPhasePriceEdit(Guid Id, bool Optional, decimal? Price);

/// <summary>El tipo de servicio y el valor de un ítem; un valor nulo lo reparte el agregado.</summary>
public sealed record ProjectItemPriceEdit(Guid Id, Guid? ServiceTypeId, decimal? Value);

/// <summary>
/// El cuerpo de un guardado de precio, ya validado por la aplicación: lo que <see cref="Quotation.ApplyProjectPricing"/> baja a la
/// cotización. Las fases y los ítems son exactamente los del alcance.
/// </summary>
public sealed record ProjectPricingEdit(
    ProjectPricingMode Mode,
    decimal? GlobalPrice,
    Guid? DefaultServiceTypeId,
    ProjectBillingMode BillingMode,
    IReadOnlyList<ProjectRoleRate> Rates,
    IReadOnlyList<ProjectPhasePriceEdit> Phases,
    IReadOnlyList<ProjectItemPriceEdit> Items,
    ProjectSupport Support,
    IReadOnlyList<ProjectMilestone> Milestones,
    int? CutDay = null,
    bool AdvanceRequired = false);
