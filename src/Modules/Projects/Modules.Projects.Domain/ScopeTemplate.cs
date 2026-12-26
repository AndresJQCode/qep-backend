using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Projects.Domain;

/// <summary>Los topes de una plantilla de alcance (spec 2026-12-15). Los de texto repiten los de <c>ProjectPlanLimits</c> de Quotations
/// donde existen (fase 200, ítem 2000): Projects no ve Quotations, y la rebanada 2 copia la plantilla a la cotización.</summary>
public static class ScopeTemplateLimits
{
    public const int NameMaxLength = 120;
    public const int Phases = 30;

    /// <summary>Cuenta los ítems de las fases más los sueltos.</summary>
    public const int Items = 300;

    public const int PhaseNameMaxLength = 200;
    public const int ItemTextMaxLength = 2000;
    public const int ItemDetailMaxLength = 4000;

    /// <summary>Supuestos y exclusiones, cada uno.</summary>
    public const int NotesMaxLength = 4000;

    /// <summary>Horas de una estimación: mayores que cero, hasta este tope y con a lo sumo dos decimales.</summary>
    public const decimal MaxHours = 10_000m;

    /// <summary>La duración de una fase, en días hábiles enteros.</summary>
    public const int MinPhaseBusinessDays = 1;

    public const int MaxPhaseBusinessDays = 1000;
}

/// <summary>Las horas de un rol en un ítem. Nunca un precio: el precio sale de la tarifa del rol al cotizar (rebanada 4).</summary>
public sealed record ScopeEstimate(Guid RoleId, decimal Hours);

public sealed record ScopeItem(string Text, string? Detail, IReadOnlyList<ScopeEstimate> Estimates)
{
    // Un record compara las listas por referencia: dos ítems con las mismas estimaciones serían distintos.
    public bool Equals(ScopeItem? other) =>
        other is not null
        && Text == other.Text
        && Detail == other.Detail
        && Estimates.SequenceEqual(other.Estimates);

    public override int GetHashCode() => HashCode.Combine(Text, Detail, Estimates.Count);
}

/// <summary>Una fase de la plantilla. <paramref name="DurationBusinessDays"/> es nulo si no se sabe (también en una plantilla guardada
/// antes de que existiera).</summary>
public sealed record ScopePhase(string Name, bool Optional, IReadOnlyList<ScopeItem> Items, int? DurationBusinessDays = null)
{
    public bool Equals(ScopePhase? other) =>
        other is not null
        && Name == other.Name
        && Optional == other.Optional
        && DurationBusinessDays == other.DurationBusinessDays
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Name, Optional, DurationBusinessDays, Items.Count);
}

/// <summary>El contenido de una plantilla: fases, ítems sueltos, supuestos y exclusiones (texto). Es una foto que viaja y se
/// reemplaza entera y nunca se consulta por campo, por eso se guarda como <c>jsonb</c>. Ningún campo de precio.</summary>
public sealed record ScopeTemplateContent(
    IReadOnlyList<ScopePhase> Phases,
    IReadOnlyList<ScopeItem> Items,
    string Assumptions,
    string Exclusions)
{
    /// <summary>Cómo se guarda y se lee el contenido; lo usa el <c>DbContext</c> y lo prueba el viaje de ida y vuelta.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    [JsonIgnore]
    public int PhaseCount => Phases.Count;

    /// <summary>Los ítems de las fases más los sueltos.</summary>
    [JsonIgnore]
    public int ItemCount => Phases.Sum(phase => phase.Items.Count) + Items.Count;

    public bool Equals(ScopeTemplateContent? other) =>
        other is not null
        && Assumptions == other.Assumptions
        && Exclusions == other.Exclusions
        && Phases.SequenceEqual(other.Phases)
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Phases.Count, Items.Count, Assumptions, Exclusions);
}

/// <summary>Plantilla de alcance (<c>ScopeTemplate</c>): fases, ítems y horas reutilizables, sin precios. Se reemplaza entera.</summary>
public sealed class ScopeTemplate
{
    private ScopeTemplate()
    {
        Name = string.Empty;
        Content = null!;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    public ScopeTemplateContent Content { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ScopeTemplate Create(Guid tenantId, string name, ScopeTemplateContent content, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = NormalizeName(name),
            Content = content,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

    public void Update(string name, ScopeTemplateContent content, DateTimeOffset now)
    {
        Name = NormalizeName(name);
        Content = content;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > ScopeTemplateLimits.NameMaxLength)
        {
            throw new ArgumentException($"A template name has 1 to {ScopeTemplateLimits.NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }
}
