using System.Net;
using BuildingBlocks.Domain.Localization;

namespace Modules.Notifications.Application;

/// <summary>
/// Lo que necesita el correo de una cotización de proyecto: destinatario, el nombre de la empresa, el número de la cotización, el
/// nombre del proyecto (lo escribió el líder), la vigencia ya formateada con el formato regional de la empresa y el enlace de
/// aprobación (<c>{AppBaseUrl}/cotizacion/{slug}#token=…</c>). El enlace lleva el token: nunca va a un log ni a una evidencia.
/// </summary>
public sealed record ProjectQuotationEmailInput(
    string ToAddress,
    string TenantName,
    string QuotationNumber,
    string ProjectName,
    string ValidUntil,
    Uri ApprovalUrl,
    string Language);

/// <summary>
/// El correo que recibe el cliente al enviarle una cotización de proyecto (spec 2026-12-15 de envío, D-8): el resumen y el enlace a la
/// página donde la lee y la aprueba. El enlace va como <see cref="Uri.AbsoluteUri"/> y escapado en el HTML; el nombre del proyecto y el de
/// la empresa también (los escribió una persona). El asunto nunca lleva el enlace. Tutea, como todo texto del producto; en
/// <c>es-ES</c> el documento es un «presupuesto».
/// </summary>
public static class ProjectQuotationEmailTemplate
{
    public const string TemplateRef = "quotations.project-quotation.v1";

    public static EmailMessage Render(ProjectQuotationEmailInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.ApprovalUrl);
        var spain = SupportedLanguages.OrDefault(input.Language) == SupportedLanguages.SpainSpanish;
        var document = spain ? "presupuesto" : "cotización";
        var article = spain ? "el" : "la";
        // La concordancia sigue al género del documento: «presupuesto» masculino, «cotización» femenino.
        var ending = spain ? "o" : "a";
        var subject = $"{input.TenantName} te envía {article} {document} {input.QuotationNumber}";
        var url = input.ApprovalUrl.AbsoluteUri;

        var textBody =
            $"Hola,\n\n" +
            $"{input.TenantName} te envía {article} {document} {input.QuotationNumber} del proyecto «{input.ProjectName}». " +
            $"Es válid{ending} hasta el {input.ValidUntil}.\n\n" +
            $"Revísal{ending} y apruébal{ending} en este enlace:\n\n" +
            $"{url}\n\n" +
            $"El enlace es personal: no lo compartas. Si necesitas cambios, responde a {input.TenantName} y te enviaremos una versión nueva.\n";

        var htmlBody =
            $"<p>Hola,</p>" +
            $"<p>{Html(input.TenantName)} te envía {article} {document} <strong>{Html(input.QuotationNumber)}</strong> del proyecto " +
            $"«{Html(input.ProjectName)}». {Html($"Es válid{ending}")} hasta el {Html(input.ValidUntil)}.</p>" +
            $"<p><a href=\"{Html(url)}\">{Html($"Revisa y aprueba {article} {document}")}</a></p>" +
            $"<p>{Html("Si el enlace no abre, copia esta dirección en tu navegador:")} {Html(url)}</p>" +
            $"<p>{Html($"El enlace es personal: no lo compartas. Si necesitas cambios, responde a {input.TenantName} y te enviaremos una versión nueva.")}</p>";

        return new EmailMessage(input.ToAddress, subject, htmlBody, textBody);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
