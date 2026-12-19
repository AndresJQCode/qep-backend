using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Projects.Domain;

/// <summary>Las horas de un rol en un ítem cotizado. Son horas, no precio: la rebanada de tiempo las compara con lo registrado.</summary>
public sealed record QuotedEstimate(Guid RoleId, decimal Hours);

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
}

/// <summary><c>Accepted</c> vale verdadero en las fases obligatorias y, en las opcionales, sólo si el cliente la aceptó al aprobar.</summary>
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
}

/// <summary>Dónde está un ítem en el alcance: en una fase o suelto (<see cref="Phase"/> <c>null</c>).</summary>
public sealed record QuotedItemLocation(QuotedItem Item, QuotedPhase? Phase);

/// <summary>
/// El alcance aprobado de una cotización de proyecto, congelado al crear el proyecto: fases (también las opcionales no aceptadas),
/// ítems sueltos, supuestos, exclusiones y las horas por rol de cada ítem. Es una foto que nunca se consulta por campo, por eso se guarda
/// como <c>jsonb</c> (calco de <see cref="ScopeTemplateContent"/>). Ningún campo de precio: ni el de la fase ni el valor del ítem tienen
/// dónde caer.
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
    public IReadOnlyList<QuotedPhase> ExcludedOptionalPhases => Phases.Where(phase => phase.Optional && !phase.Accepted).ToList();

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

    public bool Equals(QuotedScope? other) =>
        other is not null
        && Assumptions == other.Assumptions
        && Exclusions == other.Exclusions
        && Phases.SequenceEqual(other.Phases)
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Phases.Count, Items.Count, Assumptions, Exclusions);
}
