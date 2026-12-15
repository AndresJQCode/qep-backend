namespace Modules.Support.Domain;

/// <summary>De qué cosa de otro módulo nació una tarea. Se guarda y viaja por nombre (<c>origin_kind</c>, con un <c>CHECK</c> de lista
/// cerrada); lo lee el frontend para armar el enlace de vuelta, así que un valor nuevo va al final.</summary>
public enum SupportTaskOriginKind
{
    ProjectQuotation,
}

/// <summary>
/// Spec 2026-12-15: el enlace de vuelta de una tarea. <see cref="Id"/> es la cosa que la originó (una cotización de proyecto) y
/// <see cref="Label"/> es la foto de su nombre al crear la tarea: renombrar la cosa no la cambia. Lo arma el sistema, no una persona,
/// así que una entrada inválida es <see cref="ArgumentException"/> y no un error de dominio con código. Nada lo cambia después.
/// </summary>
public sealed record SupportTaskOrigin(SupportTaskOriginKind Kind, Guid Id, string Label)
{
    public const int LabelMaxLength = 200;

    public static SupportTaskOrigin Create(SupportTaskOriginKind kind, Guid id, string label)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A task origin needs the id of what it points to.", nameof(id));
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            throw new ArgumentException("A task origin needs a label.", nameof(label));
        }

        var trimmed = label.Trim();
        return new SupportTaskOrigin(kind, id, trimmed.Length > LabelMaxLength ? trimmed[..LabelMaxLength] : trimmed);
    }
}
