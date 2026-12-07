using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.5, DV-12: antes de que la pregunta viaje se le quita lo obvio (correos y números
/// largos) y así mismo se guarda en el registro. No garantiza que no quede un dato personal; los ángulos los quita el puerto de Ai.
/// </summary>
public static partial class IntelligenceQuestionText
{
    public static string Redact(string question)
    {
        ArgumentNullException.ThrowIfNull(question);

        // Primero los invisibles: uno metido en medio de un número o un correo no puede esconderlo.
        var visible = new StringBuilder(question.Length);
        foreach (var rune in question.EnumerateRunes())
        {
            if (Rune.IsControl(rune) && Rune.IsWhiteSpace(rune))
            {
                visible.Append(' ');
            }
            else if (!Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format)
            {
                visible.Append(rune.ToString());
            }
        }

        var redacted = LongDigitRun().Replace(Email().Replace(visible.ToString(), "[correo omitido]"), "[número omitido]").Trim();

        // Un reemplazo puede alargar el texto: se corta a lo que admite la columna, sin partir un carácter.
        if (redacted.Length <= IntelligenceAiRequest.QuestionMaxLength)
        {
            return redacted;
        }

        var length = IntelligenceAiRequest.QuestionMaxLength;
        return redacted[..(char.IsHighSurrogate(redacted[length - 1]) ? length - 1 : length)];
    }

    [GeneratedRegex(@"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}\-]+(\.[\p{L}\p{N}\-]+)+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Email();

    // Siete o más dígitos, con espacios, puntos o guiones entre ellos.
    [GeneratedRegex(@"\d(?:[ .\-]*\d){6,}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LongDigitRun();
}
