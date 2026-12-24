using Modules.Notifications.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>
/// El correo de la prefactura (spec 2026-12-23, tarjeta 659): la nota, el total, la cuenta a la que se transfiere y el enlace para responderla,
/// o la frase de a quién escribir cuando la página no existe. Lo que escribió una persona va escapado en el HTML y el asunto nunca lleva el
/// enlace. Las aserciones sobre tildes miran el texto plano: <c>WebUtility.HtmlEncode</c> escribe las tildes como entidades numéricas.
/// </summary>
public sealed class ProjectPreInvoiceEmailTemplateTests
{
    private static readonly Uri PageUrl = new("https://app.example.com/prefactura/acme#token=abc_DEF-123");

    private static ProjectPreInvoiceEmailInput Input() =>
        new(
            "compras@example.com", "Acme", "7", "Portal de pacientes", "Anticipo", "US$ 4.570.000,00", "Bancolombia", "100-USD", "USD",
            "Gracias por tu confianza", PageUrl);

    [Fact]
    public void TheEmailCarriesTheNoteTheTotalTheAccountAndTheLink()
    {
        var message = ProjectPreInvoiceEmailTemplate.Render(Input());

        Assert.Equal("compras@example.com", message.ToAddress);
        Assert.Equal("Acme te envía la prefactura 7", message.Subject);
        Assert.DoesNotContain("abc_DEF-123", message.Subject, StringComparison.Ordinal);
        Assert.Null(message.Attachments);
        foreach (var expected in new[]
        {
            "por US$ 4.570.000,00", "Concepto: Anticipo", "Gracias por tu confianza", "Banco: Bancolombia", "Número: 100-USD",
            "Moneda: USD", "Revísala y respóndela en este enlace:", "https://app.example.com/prefactura/acme#token=abc_DEF-123",
        })
        {
            Assert.Contains(expected, message.TextBody, StringComparison.Ordinal);
        }

        Assert.Contains(
            "href=\"https://app.example.com/prefactura/acme#token=abc_DEF-123\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Gracias por tu confianza", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("100-USD", message.HtmlBody, StringComparison.Ordinal);
        foreach (var voseo in new[] { "revisá", "Revisá", "aprobá", "Aprobá", "tenés", "podés", "elegí" })
        {
            Assert.DoesNotContain(voseo, message.TextBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void WithoutAPageItSaysWhomToContact()
    {
        var message = ProjectPreInvoiceEmailTemplate.Render(Input() with { Url = null });

        Assert.Contains("Para aceptarla o pedir cambios, comunícate con Acme.", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Para aceptarla o pedir cambios", message.HtmlBody, StringComparison.Ordinal);
        foreach (var body in new[] { message.TextBody!, message.HtmlBody })
        {
            Assert.DoesNotContain("href", body, StringComparison.Ordinal);
            Assert.DoesNotContain("http", body, StringComparison.Ordinal);
            Assert.DoesNotContain("en este enlace", body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void WithoutANoteItsParagraphIsMissing(string? note)
    {
        var message = ProjectPreInvoiceEmailTemplate.Render(Input() with { Note = note });

        Assert.Contains("Concepto: Anticipo\n\nCuenta para la transferencia:", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<p></p>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatPeopleWriteIsEscaped()
    {
        var message = ProjectPreInvoiceEmailTemplate.Render(Input() with
        {
            Note = "<script>x</script>\r\nLínea 2",
            TenantName = "Verde & <Cia>",
            ProjectName = "Portal <b>",
            Concept = "Anticipo <i>",
            BankName = "Banco <i>",
        });

        Assert.Contains("&lt;script&gt;x&lt;/script&gt;<br>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Verde &amp; &lt;Cia&gt;", message.HtmlBody, StringComparison.Ordinal);
        foreach (var tag in new[] { "<script>", "<Cia>", "<b>", "<i>" })
        {
            Assert.DoesNotContain(tag, message.HtmlBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheLinkIsBuiltEscapedFromTheAppBaseUrl() =>
        Assert.Equal(
            "http://localhost:3002/prefactura/a%2Fb#token=a%2Bb",
            AccountLinks.ProjectPreInvoice("http://localhost:3002/", "a/b", "a+b"));
}
