namespace Modules.Wms.Application;

/// <summary>PostgreSQL no admite el carácter nulo en <c>text</c> ni en <c>jsonb</c>: sin esta regla sale como 500. <c>Trim()</c> no lo
/// quita.</summary>
internal static class TextRules
{
    /// <summary>Un nulo pasa: que sea obligatorio es otra regla.</summary>
    public static bool HasNoNullCharacter(string? text) => text is null || !text.Contains('\0', StringComparison.Ordinal);
}
