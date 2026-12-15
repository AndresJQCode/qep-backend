using Modules.Notifications.Application;
using Modules.Tenancy.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-12: el cuerpo común de los correos de «exportación lista»; los textos de cada exportación los fija su plantilla.</summary>
public sealed class ExportReadyEmailTests
{
    private static readonly DateTimeOffset ExpiresAt = new(2026, 9, 1, 14, 30, 0, TimeSpan.Zero);

    private static readonly EmailRegionalFormat Colombian =
        EmailRegionalFormat.Colombian(TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"));

    private static readonly ExportReadyEmailText Text =
        new("Asunto de prueba", "La exportación de prueba que solicitaste ya está lista:", "1 cosa", "cosas");

    private const string Link = "https://qep.example/exports/x?tenantId=y&z=1";

    [Fact]
    public void TheTextCarriesTheSubjectTheLeadTheCountAndTheLinkRaw()
    {
        var message = ExportReadyEmail.Render("a@b.co", Text, Link, "archivo.xlsx", 3, ExpiresAt, Colombian);

        Assert.Equal("Asunto de prueba", message.Subject);
        Assert.Contains(
            "La exportación de prueba que solicitaste ya está lista: archivo.xlsx (3 cosas).", message.TextBody, StringComparison.Ordinal);
        Assert.Contains(Link, message.TextBody, StringComparison.Ordinal);
        Assert.Contains("El enlace vence el ", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHtmlEscapesTheLinkAndTheFileName()
    {
        var message = ExportReadyEmail.Render("a@b.co", Text, Link, "<b>archivo</b>.xlsx", 3, ExpiresAt, Colombian);

        Assert.Contains("href=\"https://qep.example/exports/x?tenantId=y&amp;z=1\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ASingleRowUsesTheSingularText()
    {
        var message = ExportReadyEmail.Render("a@b.co", Text, Link, "archivo.xlsx", 1, ExpiresAt, Colombian);

        Assert.Contains("(1 cosa)", message.TextBody, StringComparison.Ordinal);
    }
}
