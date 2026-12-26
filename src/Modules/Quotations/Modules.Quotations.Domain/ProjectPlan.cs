using System.Text.Json.Serialization;
using BuildingBlocks.Domain;

namespace Modules.Quotations.Domain;

/// <summary>
/// La etapa de una cotización de proyecto con plan (spec 2026-12-15 §2): el estimador arma el alcance y las horas
/// (<see cref="Estimating"/>), el líder le pone precio (<see cref="Pricing"/>) y queda lista para el cliente
/// (<see cref="Ready"/>). Se guarda por nombre, con espejo en <c>project_stage</c>.
/// </summary>
public enum ProjectQuotationStage
{
    Estimating,
    Pricing,
    Ready
}

/// <summary>Las horas de un rol en un ítem. El rol es el de la configuración de Proyectos (<c>RoleId</c>); aquí es una
/// referencia blanda, sin FK ni acoplamiento entre módulos.</summary>
public sealed record ProjectPlanEstimate(Guid RoleId, decimal Hours);

/// <summary>
/// Un ítem del alcance: texto, detalle y las horas que cada rol le dedica. <paramref name="ServiceTypeId"/> y
/// <paramref name="Value"/> son del precio que le pone el líder (rebanada 4): viven en el ítem para que el guardado del
/// alcance los conserve por id y un ítem quitado se lleve los suyos. Nadie los escribe en esta rebanada.
/// </summary>
public sealed record ProjectPlanItem(
    Guid Id,
    string Text,
    string? Detail,
    IReadOnlyList<ProjectPlanEstimate> Estimates,
    Guid? ServiceTypeId = null,
    decimal? Value = null)
{
    // Un record compara las listas por referencia: dos ítems con las mismas estimaciones serían distintos.
    public bool Equals(ProjectPlanItem? other) =>
        other is not null
        && Id == other.Id
        && Text == other.Text
        && Detail == other.Detail
        && ServiceTypeId == other.ServiceTypeId
        && Value == other.Value
        && Estimates.SequenceEqual(other.Estimates);

    public override int GetHashCode() => HashCode.Combine(Id, Text, Detail, ServiceTypeId, Value, Estimates.Count);
}

/// <summary>Una fase del alcance. Una fase <paramref name="Optional"/> la puede aceptar o no el cliente y no suma al
/// total. <paramref name="Price"/> lo pone el líder (rebanada 4) y se conserva por id, como los del ítem.
/// <paramref name="DurationBusinessDays"/> son los días hábiles que dura la fase, o nulo si no se sabe (también en un plan
/// guardado antes de que existiera).</summary>
public sealed record ProjectPlanPhase(
    Guid Id, string Name, bool Optional, IReadOnlyList<ProjectPlanItem> Items, decimal? Price = null,
    int? DurationBusinessDays = null)
{
    public bool Equals(ProjectPlanPhase? other) =>
        other is not null
        && Id == other.Id
        && Name == other.Name
        && Optional == other.Optional
        && Price == other.Price
        && DurationBusinessDays == other.DurationBusinessDays
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Optional, Price, DurationBusinessDays, Items.Count);
}

/// <summary>Los topes del plan (spec 2026-12-15 §2). Los que comparten nombre con <c>ScopeTemplateLimits</c> (Projects)
/// repiten su valor, porque la pantalla copia una plantilla al alcance; los amarra una prueba de paridad.</summary>
public static class ProjectPlanLimits
{
    public const int NameMaxLength = 200;
    public const int ClientRequestMaxLength = 4000;
    public const int Phases = 30;

    /// <summary>Entre las fases y los ítems sueltos.</summary>
    public const int Items = 300;

    public const int PhaseNameMaxLength = 200;
    public const int ItemTextMaxLength = 2000;
    public const int ItemDetailMaxLength = 4000;

    /// <summary>Supuestos y exclusiones.</summary>
    public const int NotesMaxLength = 4000;

    /// <summary>Las horas de una estimación, con dos decimales.</summary>
    public const decimal MaxHours = 10_000m;

    /// <summary>La duración de una fase, en días hábiles enteros.</summary>
    public const int MinPhaseBusinessDays = 1;

    public const int MaxPhaseBusinessDays = 1000;

    public const int ReturnNoteMaxLength = 2000;
    public const int CommentTextMaxLength = 4000;
    public const int CommentMaxFiles = 5;
}

/// <summary>Qué le falta al alcance para pasar a precio (la lista «Para pasarla a precio» de la pantalla).</summary>
public enum ProjectPlanGapCode
{
    /// <summary>No hay ningún ítem en todo el alcance.</summary>
    ScopeEmpty,

    PhaseNameMissing,
    PhaseWithoutItems,
    ItemTextMissing,
    ItemWithoutEstimate
}

/// <param name="PhaseId">La fase del hueco; <c>null</c> en los ítems sueltos y en <see cref="ProjectPlanGapCode.ScopeEmpty"/>.</param>
/// <param name="Count">Cuántos ítems (o 1 en los huecos de la fase).</param>
public sealed record ProjectPlanGap(ProjectPlanGapCode Code, Guid? PhaseId, int Count);

/// <summary>Las horas de un rol en todo el alcance.</summary>
public sealed record ProjectPlanRoleHours(Guid RoleId, decimal Hours);

/// <summary>Lo que lleva armado el alcance. Las horas incluyen las fases opcionales: la pantalla las suma todas.
/// <paramref name="HoursByRole"/> trae sólo los roles con horas, en el orden de su primera aparición.</summary>
public sealed record ProjectPlanProgress(
    int Phases,
    int Items,
    decimal Hours,
    IReadOnlyList<ProjectPlanRoleHours> HoursByRole,
    int ItemsWithoutEstimate);

/// <summary>
/// El alcance de una cotización de proyecto con plan: fases, ítems sueltos, supuestos y exclusiones. Es una foto que
/// viaja entera (<c>jsonb</c>) y se reemplaza completa.
///
/// <see cref="Create"/> es el punto de entrada y hace cumplir las reglas; el 422 de cada campo lo da antes el validador
/// de la aplicación, así que esto es la red del dominio y lanza <see cref="ArgumentException"/>. Un nombre de fase o un
/// texto de ítem vacíos valen (D-7): el alcance se guarda mientras se escribe y <see cref="Gaps"/> los reporta.
/// </summary>
public sealed record ProjectPlanScope(
    IReadOnlyList<ProjectPlanPhase> Phases,
    IReadOnlyList<ProjectPlanItem> Items,
    string Assumptions,
    string Exclusions)
{
    public static ProjectPlanScope Empty { get; } = new([], [], string.Empty, string.Empty);

    [JsonIgnore]
    public int ItemCount => Items.Count + Phases.Sum(phase => phase.Items.Count);

    /// <summary>Los roles con alguna estimación, para saber cuáles ya estaban guardados.</summary>
    [JsonIgnore]
    public IReadOnlySet<Guid> RoleIds =>
        AllItems().SelectMany(item => item.Estimates).Select(estimate => estimate.RoleId).ToHashSet();

    public static ProjectPlanScope Create(
        IReadOnlyList<ProjectPlanPhase> phases,
        IReadOnlyList<ProjectPlanItem> items,
        string assumptions,
        string exclusions)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(assumptions);
        ArgumentNullException.ThrowIfNull(exclusions);
        if (phases.Count > ProjectPlanLimits.Phases)
        {
            throw new ArgumentException(
                $"A project plan scope has at most {ProjectPlanLimits.Phases} phases.", nameof(phases));
        }

        EnsureLength(assumptions, ProjectPlanLimits.NotesMaxLength, "The assumptions", nameof(assumptions));
        EnsureLength(exclusions, ProjectPlanLimits.NotesMaxLength, "The exclusions", nameof(exclusions));
        var ids = new HashSet<Guid>();
        // Copias: el alcance no cambia si quien lo armó sigue tocando sus listas.
        var looseItems = CopyItems(items, ids, nameof(items));
        var copiedPhases = new ProjectPlanPhase[phases.Count];
        for (var index = 0; index < phases.Count; index++)
        {
            var phase = phases[index] ?? throw new ArgumentException("A phase cannot be null.", nameof(phases));
            ArgumentNullException.ThrowIfNull(phase.Name);
            EnsureLength(phase.Name, ProjectPlanLimits.PhaseNameMaxLength, "A phase name", nameof(phases));
            EnsurePriceIsNotNegative(phase.Price, nameof(phases));
            EnsureDuration(phase.DurationBusinessDays, nameof(phases));
            EnsureUnique(phase.Id, ids, nameof(phases));
            var phaseItems = CopyItems(
                phase.Items ?? throw new ArgumentException("A phase needs its item list.", nameof(phases)),
                ids,
                nameof(phases));
            copiedPhases[index] = phase with { Items = phaseItems };
        }

        var scope = new ProjectPlanScope(copiedPhases, looseItems, assumptions, exclusions);
        if (scope.ItemCount > ProjectPlanLimits.Items)
        {
            throw new ArgumentException(
                $"A project plan scope has at most {ProjectPlanLimits.Items} items.", nameof(items));
        }

        return scope;
    }

    /// <summary>
    /// Esta estructura con los precios de <paramref name="saved"/> (CA-3): cada fase toma el <c>Price</c> de la guardada
    /// con su mismo id, y cada ítem el <c>ServiceTypeId</c> y el <c>Value</c> del guardado con su id, esté en una fase o
    /// suelto. Lo que traiga <c>this</c> se descarta y lo nuevo queda en <c>null</c>.
    /// </summary>
    public ProjectPlanScope WithPricingOf(ProjectPlanScope saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var savedPhases = saved.Phases.ToDictionary(phase => phase.Id, phase => phase.Price);
        var savedItems = saved.AllItems().ToDictionary(item => item.Id);

        ProjectPlanItem Priced(ProjectPlanItem item) =>
            savedItems.TryGetValue(item.Id, out var before)
                ? item with { ServiceTypeId = before.ServiceTypeId, Value = before.Value }
                : item with { ServiceTypeId = null, Value = null };

        return this with
        {
            Phases =
            [
                .. Phases.Select(phase => phase with
                {
                    Price = savedPhases.GetValueOrDefault(phase.Id),
                    Items = [.. phase.Items.Select(Priced)]
                })
            ],
            Items = [.. Items.Select(Priced)]
        };
    }

    /// <summary>
    /// Este alcance para una cotización nueva (spec 794): la misma estructura y las mismas horas, con ids nuevos de fase
    /// e ítem y sin precios (<c>Price</c>, <c>ServiceTypeId</c> y <c>Value</c> quedan en <c>null</c>). Un campo de precio
    /// nuevo en una fase o un ítem se limpia aquí. La duración de cada fase no es un precio: se copia.
    /// </summary>
    public ProjectPlanScope CopyForNewQuotation()
    {
        static ProjectPlanItem Copy(ProjectPlanItem item) =>
            item with { Id = Guid.CreateVersion7(), ServiceTypeId = null, Value = null };

        return Create(
            [
                .. Phases.Select(phase => phase with
                {
                    Id = Guid.CreateVersion7(),
                    Price = null,
                    Items = [.. phase.Items.Select(Copy)]
                })
            ],
            [.. Items.Select(Copy)],
            Assumptions,
            Exclusions);
    }

    /// <summary>Los días hábiles de las fases incluidas, una tras otra: las obligatorias y las opcionales aceptadas.
    /// Nulo si falta la duración de alguna o si no hay ninguna fase incluida: nunca una suma parcial.</summary>
    public int? TotalBusinessDays(IReadOnlySet<Guid> acceptedOptionalPhaseIds)
    {
        ArgumentNullException.ThrowIfNull(acceptedOptionalPhaseIds);
        var included = Phases
            .Where(phase => !phase.Optional || acceptedOptionalPhaseIds.Contains(phase.Id))
            .ToList();
        return included.Count == 0 || included.Any(phase => phase.DurationBusinessDays is null)
            ? null
            : included.Sum(phase => phase.DurationBusinessDays);
    }

    public ProjectPlanProgress Progress()
    {
        var items = AllItems().ToList();
        var byRole = new List<ProjectPlanRoleHours>();
        foreach (var estimate in items.SelectMany(item => item.Estimates))
        {
            var position = byRole.FindIndex(role => role.RoleId == estimate.RoleId);
            if (position < 0)
            {
                byRole.Add(new ProjectPlanRoleHours(estimate.RoleId, estimate.Hours));
            }
            else
            {
                byRole[position] = byRole[position] with { Hours = byRole[position].Hours + estimate.Hours };
            }
        }

        return new ProjectPlanProgress(
            Phases.Count,
            items.Count,
            byRole.Sum(role => role.Hours),
            byRole,
            items.Count(item => item.Estimates.Count == 0));
    }

    /// <summary>Lo que falta para pasar a precio, en el orden de la pantalla: sin ningún ítem, sólo
    /// <see cref="ProjectPlanGapCode.ScopeEmpty"/>; si no, por cada fase en orden (nombre, ítems, textos, estimaciones) y
    /// al final los ítems sueltos.</summary>
    public IReadOnlyList<ProjectPlanGap> Gaps()
    {
        if (ItemCount == 0)
        {
            return [new ProjectPlanGap(ProjectPlanGapCode.ScopeEmpty, null, 1)];
        }

        var gaps = new List<ProjectPlanGap>();
        foreach (var phase in Phases)
        {
            if (string.IsNullOrWhiteSpace(phase.Name))
            {
                gaps.Add(new ProjectPlanGap(ProjectPlanGapCode.PhaseNameMissing, phase.Id, 1));
            }

            if (phase.Items.Count == 0)
            {
                gaps.Add(new ProjectPlanGap(ProjectPlanGapCode.PhaseWithoutItems, phase.Id, 1));
            }

            AddItemGaps(gaps, phase.Id, phase.Items);
        }

        AddItemGaps(gaps, null, Items);
        return gaps;
    }

    // Un record compara las listas por referencia: sin esto, un alcance releído de la base sería siempre «otro».
    public bool Equals(ProjectPlanScope? other) =>
        other is not null
        && Assumptions == other.Assumptions
        && Exclusions == other.Exclusions
        && Phases.SequenceEqual(other.Phases)
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Assumptions, Exclusions, Phases.Count, Items.Count);

    private IEnumerable<ProjectPlanItem> AllItems() => Phases.SelectMany(phase => phase.Items).Concat(Items);

    private static void AddItemGaps(List<ProjectPlanGap> gaps, Guid? phaseId, IReadOnlyList<ProjectPlanItem> items)
    {
        var withoutText = items.Count(item => string.IsNullOrWhiteSpace(item.Text));
        if (withoutText > 0)
        {
            gaps.Add(new ProjectPlanGap(ProjectPlanGapCode.ItemTextMissing, phaseId, withoutText));
        }

        var withoutEstimate = items.Count(item => item.Estimates.Count == 0);
        if (withoutEstimate > 0)
        {
            gaps.Add(new ProjectPlanGap(ProjectPlanGapCode.ItemWithoutEstimate, phaseId, withoutEstimate));
        }
    }

    private static ProjectPlanItem[] CopyItems(
        IReadOnlyList<ProjectPlanItem> items, HashSet<Guid> ids, string parameterName)
    {
        var copies = new ProjectPlanItem[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index] ?? throw new ArgumentException("An item cannot be null.", parameterName);
            ArgumentNullException.ThrowIfNull(item.Text);
            EnsureLength(item.Text, ProjectPlanLimits.ItemTextMaxLength, "An item text", parameterName);
            EnsureLength(item.Detail ?? string.Empty, ProjectPlanLimits.ItemDetailMaxLength, "An item detail", parameterName);
            EnsureUnique(item.Id, ids, parameterName);
            EnsurePriceIsNotNegative(item.Value, parameterName);
            var estimates = item.Estimates
                ?? throw new ArgumentException("An item needs its estimate list.", parameterName);
            var roles = new HashSet<Guid>();
            foreach (var estimate in estimates)
            {
                if (estimate is null)
                {
                    throw new ArgumentException("An estimate cannot be null.", parameterName);
                }

                if (!roles.Add(estimate.RoleId))
                {
                    throw new ArgumentException(
                        $"The role '{estimate.RoleId}' repeats within an item.", parameterName);
                }

                EnsureHours(estimate.Hours, parameterName);
            }

            copies[index] = item with { Estimates = [.. estimates] };
        }

        return copies;
    }

    private static void EnsureHours(decimal hours, string parameterName)
    {
        if (hours <= 0 || hours > ProjectPlanLimits.MaxHours || decimal.Round(hours, 2) != hours)
        {
            throw new ArgumentException(
                $"The hours of an estimate are above 0 and at most {ProjectPlanLimits.MaxHours}, with two decimals.",
                parameterName);
        }
    }

    private static void EnsureDuration(int? businessDays, string parameterName)
    {
        if (businessDays is < ProjectPlanLimits.MinPhaseBusinessDays or > ProjectPlanLimits.MaxPhaseBusinessDays)
        {
            throw new ArgumentException(
                $"The duration of a phase goes from {ProjectPlanLimits.MinPhaseBusinessDays} to {ProjectPlanLimits.MaxPhaseBusinessDays} business days.",
                parameterName);
        }
    }

    private static void EnsureLength(string text, int maxLength, string what, string parameterName)
    {
        if (text.Length > maxLength)
        {
            throw new ArgumentException($"{what} takes at most {maxLength} characters.", parameterName);
        }
    }

    private static void EnsureUnique(Guid id, HashSet<Guid> ids, string parameterName)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException($"The id '{id}' repeats within the project plan scope.", parameterName);
        }
    }

    private static void EnsurePriceIsNotNegative(decimal? price, string parameterName)
    {
        if (price < 0)
        {
            throw new ArgumentException("A project price cannot be negative.", parameterName);
        }
    }
}

/// <summary>La cabecera que escribe el líder: nombre, lo que pidió el cliente, el estimador y la fecha prometida.</summary>
public sealed record ProjectPlanHeader(string Name, string ClientRequest, Guid EstimatorMemberId, DateOnly? PromisedOn);

/// <summary>
/// El plan de una cotización de proyecto (spec 2026-12-15 §2): cabecera, etapa y alcance, como una foto <c>jsonb</c> con
/// espejos en columnas (<c>project_stage</c>, <c>project_name</c>, <c>project_estimator_id</c>) que sólo escribe el
/// agregado. La igualdad es por valor: el <see cref="Scope"/> ya compara sus listas.
/// <paramref name="EstimationTaskId"/> es la tarea de estimación (tarea interna de Soporte cuyo responsable es el estimador)
/// y <paramref name="EstimationStartedAt"/> cuándo el primer guardado con horas la puso en curso; los dos nulos en un plan
/// de antes (el <c>jsonb</c> viejo los lee así) y en uno sin tarea. Espejo del primero: <c>project_estimation_task_id</c>.
/// </summary>
public sealed record ProjectPlan(
    string Name,
    string ClientRequest,
    Guid EstimatorMemberId,
    DateOnly? PromisedOn,
    ProjectQuotationStage Stage,
    ProjectPlanScope Scope,
    Guid? EstimationTaskId = null,
    DateTimeOffset? EstimationStartedAt = null);

/// <summary>Los topes del título y del detalle de una tarea que se genera desde la cotización (spec 2026-12-15 §2). Repiten
/// <c>SupportTicket.SubjectMaxLength</c> y <c>DescriptionMaxLength</c>, porque la tarea la guarda Soporte; los amarra una
/// prueba de paridad.</summary>
public static class ProjectTaskLimits
{
    public const int TitleMaxLength = 200;
    public const int DetailMaxLength = 5000;
}

/// <summary>Un hueco tal como viaja en el 422 (<c>missing</c>): el nombre del enum, que el diccionario lo tiene el
/// frontend.</summary>
public sealed record ProjectPlanGapView(string Code, Guid? PhaseId, int Count);

/// <summary>
/// «Pasar a precio» con huecos (CA-4): un 422 de dominio con el código de siempre más <c>missing</c>, la misma lista
/// que el detalle trae en <c>missing[]</c>, para que la pantalla marque qué falta sin otra consulta.
/// </summary>
public sealed class ProjectPlanScopeIncompleteException : DomainException, IHasProblemExtensions
{
    public ProjectPlanScopeIncompleteException(IReadOnlyList<ProjectPlanGap> gaps)
        : base(
            ProjectErrors.ScopeIncomplete,
            "Completa lo que falta del alcance antes de pasar la cotización a precio.") =>
        ProblemExtensions = new Dictionary<string, object?>
        {
            ["missing"] = gaps.Select(gap => new ProjectPlanGapView(gap.Code.ToString(), gap.PhaseId, gap.Count)).ToList()
        };

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }
}
