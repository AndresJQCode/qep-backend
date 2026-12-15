using BuildingBlocks.Domain.Localization;
using Modules.Notifications.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>
/// El correo de la cotización de proyecto (spec 2026-12-15 de envío, D-8): lleva el enlace de aprobación escapado y el proyecto que
/// escribió una persona escapado también; el asunto nunca lleva el enlace; tutea y, en <c>es-ES</c>, dice «presupuesto». Las aserciones
/// sobre tildes miran el texto plano: <c>WebUtility.HtmlEncode</c> escribe las tildes como entidades numéricas.
/// </summary>
public sealed class ProjectQuotationEmailTemplateTests
{
    private static readonly Uri ApprovalUrl = new("https://app.example.com/cotizacion/acme#token=abc_DEF-123");

    private static ProjectQuotationEmailInput Input(string language = SupportedLanguages.Default, string projectName = "Portal <b>&") =>
        new("ana@example.com", "Acme", "COT-000123", projectName, "15/01/2027", ApprovalUrl, language);

    [Fact]
    public void TheEmailCarriesTheEscapedLinkAndTutea()
    {
        var message = ProjectQuotationEmailTemplate.Render(Input());

        Assert.Equal("ana@example.com", message.ToAddress);
        Assert.Equal("Acme te envía la cotización COT-000123", message.Subject);
        Assert.DoesNotContain("token", message.Subject, StringComparison.Ordinal);
        Assert.DoesNotContain("abc_DEF-123", message.Subject, StringComparison.Ordinal);
        Assert.Null(message.Attachments);
        Assert.Contains(
            "href=\"https://app.example.com/cotizacion/acme#token=abc_DEF-123\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Portal &lt;b&gt;&amp;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Portal <b>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("https://app.example.com/cotizacion/acme#token=abc_DEF-123", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("15/01/2027", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("cotización", message.TextBody, StringComparison.Ordinal);
        // «Cotización» es femenino: la concordancia va con ella.
        Assert.Contains("Es válida hasta el 15/01/2027.", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Revísala y apruébala en este enlace:", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Es v&#225;lida hasta el 15/01/2027.", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("presupuesto", message.TextBody, StringComparison.OrdinalIgnoreCase);
        foreach (var voseo in new[] { "revisá", "Revisá", "aprobá", "Aprobá", "tenés", "podés", "elegí" })
        {
            Assert.DoesNotContain(voseo, message.TextBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InSpainSpanishTheDocumentIsAPresupuesto()
    {
        var message = ProjectQuotationEmailTemplate.Render(Input(SupportedLanguages.SpainSpanish));

        Assert.Equal("Acme te envía el presupuesto COT-000123", message.Subject);
        Assert.Contains("presupuesto", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Es válido hasta el 15/01/2027.", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Revísalo y apruébalo en este enlace:", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("cotización", message.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cotización", message.Subject, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnknownLanguageFallsBackToTheDefault()
    {
        var message = ProjectQuotationEmailTemplate.Render(Input("fr-FR"));

        Assert.Equal("Acme te envía la cotización COT-000123", message.Subject);
    }

    [Fact]
    public void TheTenantNameIsEscapedInTheHtml()
    {
        var message = ProjectQuotationEmailTemplate.Render(Input() with { TenantName = "Verde & <Cia>" });

        Assert.Contains("Verde &amp; &lt;Cia&gt;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<Cia>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLinkOfTheApprovalIsBuiltEscapedFromTheAppBaseUrl()
    {
        Assert.Equal(
            "http://localhost:3002/cotizacion/acme#token=a%2Bb",
            AccountLinks.ProjectQuotationApproval("http://localhost:3002/", "acme", "a+b"));
        Assert.Equal(
            "https://app.example.com/cotizacion/a%2Fb#token=abc_DEF-123",
            AccountLinks.ProjectQuotationApproval("https://app.example.com", "a/b", "abc_DEF-123"));
        // El token nunca va en la query: la query llega al servidor de la SPA y el fragmento no.
        Assert.DoesNotContain(
            "?", AccountLinks.ProjectQuotationApproval("https://app.example.com", "acme", "abc_DEF-123"), StringComparison.Ordinal);
    }
}
