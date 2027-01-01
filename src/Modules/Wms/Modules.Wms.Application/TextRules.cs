using FluentValidation;

namespace Modules.Wms.Application;

/// <summary>PostgreSQL no admite el carácter nulo en <c>text</c> ni en <c>jsonb</c>: sin esta regla sale como 500. <c>Trim()</c> no lo
/// quita.</summary>
internal static class TextRules
{
    /// <summary>Un nulo pasa: que sea obligatorio es otra regla.</summary>
    public static bool HasNoNullCharacter(IEnumerable<char>? text) => text is null || !text.Contains('\0');

    /// <summary><see cref="HasNoNullCharacter"/> como regla de un texto. <paramref name="subject"/> es el campo como lo lee la
    /// persona.</summary>
    public static IRuleBuilderOptions<T, TText> MustNotHaveNullCharacter<T, TText>(this IRuleBuilder<T, TText> rule, string subject)
        where TText : IEnumerable<char>? =>
        rule.Must(text => HasNoNullCharacter(text)).WithMessage($"{subject} tiene un carácter no válido.");
}
