using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Projects.Domain;

/// <summary>Las horas de un rol en un ítem cotizado. Son horas, no precio: la rebanada de tiempo las compara con lo registrado.</summary>
public sealed record QuotedEstimate(Guid RoleId, decimal Hours)
{
    /// <summary>De horas a minutos: se suman las horas, se multiplica por 60 y se redondea <b>una sola vez</b>, con el medio alejándose de
    /// cero. La comparten el tablero y la rentabilidad; redondear por rol daría otra cifra. Es un método y no una propiedad de
    /// <see cref="QuotedItem"/> para que no entre al <c>jsonb</c>.</summary>
    public static int MinutesOf(IEnumerable<QuotedEstimate> estimates) =>
        (int)Math.Round(estimates.Sum(estimate => estimate.Hours) * 60m, 0, MidpointRounding.AwayFromZero);
}

public sealed record QuotedItem(Guid Id, string Text, string? Detail, Guid? ServiceTypeId, IReadOnlyList<QuotedEstimate> Estimates)
{
    // Un record compara las listas por referencia: dos ítems con las mismas estimaciones serían distintos.
    public bool Equals(QuotedItem? other) =>
        other is not null
        && Id == other.Id
        && Text == other.Text
        && Detail == other.Detail
        && ServiceTypeId == other.ServiceTypeId
        && Estimates.SequenceEqual(other.Estimates);

    public override int GetHashCode() => HashCode.Combine(Id, Text, Detail, ServiceTypeId, Estimates.Count);

    /// <summary>Lo estimado de varios ítems en minutos: se juntan sus horas y se redondea una sola vez
    /// (<see cref="QuotedEstimate.MinutesOf"/>).</summary>
    public static int MinutesOf(IEnumerable<QuotedItem> items) => QuotedEstimate.MinutesOf(items.SelectMany(item => item.Estimates));
}

/// <summary><c>Accepted</c> vale verdadero en las fases obligatorias y, en las opcionales, si el cliente la aceptó al aprobar o el proyecto
/// la agregó después (<see cref="QuotedScope.WithOptionalPhaseAccepted"/>, la única transición de la foto): significa «la fase está en el
/// proyecto».</summary>
public sealed record QuotedPhase(Guid Id, string Name, bool Optional, bool Accepted, IReadOnlyList<QuotedItem> Items)
{
    public bool Equals(QuotedPhase? other) =>
        other is not null
        && Id == other.Id
        && Name == other.Name
        && Optional == other.Optional
        && Accepted == other.Accepted
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Optional, Accepted, Items.Count);

    /// <summary>Opcional que el cliente no aceptó y el proyecto aún no agregó: la que <see cref="Project.AddOptionalPhase"/> admite y el
    /// tablero ofrece. Una sola definición del predicado; calculada, no se guarda en el <c>jsonb</c>.</summary>
    [JsonIgnore]
    public bool IsPendingOptional => Optional && !Accepted;

    /// <summary>Opcional que ya está en el proyecto (aceptada al aprobar o agregada después): agregarla otra vez es 409.</summary>
    [JsonIgnore]
    public bool IsAddedOptional => Optional && Accepted;
}

/// <summary>Dónde está un ítem en el alcance: en una fase o suelto (<see cref="Phase"/> <c>null</c>).</summary>
public sealed record QuotedItemLocation(QuotedItem Item, QuotedPhase? Phase);

/// <summary>
/// El alcance aprobado de una cotización de proyecto, congelado al crear el proyecto: fases (también las opcionales no aceptadas),
/// ítems sueltos, supuestos, exclusiones y las horas por rol de cada ítem. Es una foto que nunca se consulta por campo, por eso se guarda
/// como <c>jsonb</c> (calco de <see cref="ScopeTemplateContent"/>). Ningún campo de precio: ni el de la fase ni el valor del ítem tienen
/// dónde caer. No se edita: la única excepción es agregar después una fase opcional, que la reemplaza por otra instancia en la que esa sola
/// fase pasa a <c>Accepted = true</c> (<see cref="WithOptionalPhaseAccepted"/>).
/// </summary>
public sealed record QuotedScope(
    IReadOnlyList<QuotedPhase> Phases,
    IReadOnlyList<QuotedItem> Items,
    string Assumptions,
    string Exclusions)
{
    /// <summary>Cómo se guarda y se lee el alcance; lo usa el <c>DbContext</c> y lo prueba el viaje de ida y vuelta.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>Las fases que son épica, en el orden del alcance. La regla «una fase opcional es épica sólo si se aceptó» vive acá y la
    /// usan la vista previa y la creación: una sola fuente.</summary>
    [JsonIgnore]
    public IReadOnlyList<QuotedPhase> IncludedPhases => Phases.Where(phase => !phase.Optional || phase.Accepted).ToList();

    [JsonIgnore]
    public IReadOnlyList<QuotedPhase> ExcludedOptionalPhases => Phases.Where(phase => phase.IsPendingOptional).ToList();

    /// <summary>Lo estimado de lo que está en el proyecto: las fases incluidas y los ítems sueltos, con un solo redondeo. Es un método y no
    /// una propiedad para que no entre al <c>jsonb</c>.</summary>
    public int EstimatedMinutes() => QuotedItem.MinutesOf(IncludedPhases.SelectMany(phase => phase.Items).Concat(Items));

    /// <summary>Busca el ítem en las fases y después en los sueltos; <c>null</c> si no está.</summary>
    public QuotedItemLocation? Locate(Guid itemId)
    {
        foreach (var phase in Phases)
        {
            var inPhase = phase.Items.FirstOrDefault(item => item.Id == itemId);
            if (inPhase is not null)
            {
                return new QuotedItemLocation(inPhase, phase);
            }
        }

        var loose = Items.FirstOrDefault(item => item.Id == itemId);
        return loose is null ? null : new QuotedItemLocation(loose, null);
    }

    /// <summary>La fase con ese id, o <c>null</c> si no está (un id de ítem tampoco es fase).</summary>
    public QuotedPhase? FindPhase(Guid phaseId) => Phases.FirstOrDefault(phase => phase.Id == phaseId);

    /// <summary>Una foto nueva en la que sólo esa fase opcional pasa de no aceptada a aceptada; nombres, ítems, horas, supuestos y exclusiones
    /// quedan iguales y la instancia original no cambia. Una fase que no existe, que no es opcional o que ya está aceptada es un error de
    /// quien llama: el agregado y el handler ya respondieron el código.</summary>
    public QuotedScope WithOptionalPhaseAccepted(Guid phaseId)
    {
        var phase = FindPhase(phaseId);
        if (phase is not { IsPendingOptional: true })
        {
            throw new InvalidOperationException($"Phase {phaseId} is not an optional phase waiting to be added.");
        }

        return this with { Phases = Phases.Select(candidate => candidate.Id == phaseId ? candidate with { Accepted = true } : candidate).ToList() };
    }

    public bool Equals(QuotedScope? other) =>
        other is not null
        && Assumptions == other.Assumptions
        && Exclusions == other.Exclusions
        && Phases.SequenceEqual(other.Phases)
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Phases.Count, Items.Count, Assumptions, Exclusions);
}
