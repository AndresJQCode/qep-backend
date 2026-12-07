using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.5: lo que se le quita a la pregunta antes de que viaje y se guarde.</summary>
public sealed class IntelligenceQuestionTextTests
{
    [Fact]
    public void EmailsAreRedacted()
    {
        Assert.Equal(
            "Escríbele a [correo omitido], por favor.",
            IntelligenceQuestionText.Redact("  Escríbele a juan.perez+x@correo.com.co, por favor.  "));
    }

    [Theory]
    [InlineData("Mi celular es 310 456-7890.", "Mi celular es [número omitido].")]
    [InlineData("La cédula 1.023.456.789 no va", "La cédula [número omitido] no va")]
    [InlineData("pedido 1234567", "pedido [número omitido]")]
    [InlineData("llama al +57 310  456 7890 hoy", "llama al +[número omitido] hoy")]
    public void LongDigitRunsAreRedacted(string question, string expected) =>
        Assert.Equal(expected, IntelligenceQuestionText.Redact(question));

    [Fact]
    public void ShortNumbersAndCodesStay()
    {
        const string Question = "¿Qué hay en A-01-02 con 150000 unidades, 6 pasillos y 90 días? <A@2>";

        Assert.Equal(Question, IntelligenceQuestionText.Redact(Question));
    }

    [Fact]
    public void ControlCharactersGo()
    {
        Assert.Equal("uno  dos tres", IntelligenceQuestionText.Redact("uno\r\ndos\ttres\u0007\u200B"));
        // Un carácter invisible en medio no puede esconder un número.
        Assert.Equal("[número omitido]", IntelligenceQuestionText.Redact("31045\u000067\u200B890"));
    }

    [Fact]
    public void TheRedactedQuestionStillFitsTheColumn()
    {
        // Cada correo corto crece al reemplazarse: 500 caracteres pueden pasar de 500.
        var redacted = IntelligenceQuestionText.Redact(string.Join(' ', Enumerable.Repeat("a@b.co", 71)));

        Assert.True(redacted.Length <= 500);
        Assert.StartsWith("[correo omitido] [correo omitido]", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("@", redacted, StringComparison.Ordinal);
    }
}
