using System.Net;

namespace Modules.Notifications.Application;

/// <summary>
/// Lo que necesita el correo de una prefactura: destinatario, el nombre de la empresa, el número, el proyecto y el concepto (los escribió una
/// persona), el total ya formateado, la cuenta a la que se transfiere, la nota y la dirección de la página
/// (<c>{AppBaseUrl}/prefactura/{slug}#token=…</c>), o <c>null</c> mientras no exista. La dirección lleva el token: nunca va a un log.
/// </summary>
public sealed record ProjectPreInvoiceEmailInput(
    string ToAddress,
    string TenantName,
    string Number,
    string ProjectName,
    string Concept,
    string Total,
    string BankName,
    string AccountNumber,
    string AccountCurrency,
    string? Note,
    Uri? Url);

/// <summary>
/// El correo que recibe el cliente al enviarle una prefactura (spec 2026-12-23, tarjeta 659): el total, la nota, la cuenta a la que se
/// transfiere y el enlace para responderla; sin página, a quién escribir. Todo lo que escribió una persona y la dirección van escapados en el
/// HTML, la nota antes de volver sus saltos de línea <c>&lt;br&gt;</c>. El asunto nunca lleva el enlace. Tutea.
/// </summary>
public static class ProjectPreInvoiceEmailTemplate
{
    public const string TemplateRef = "projects.pre-invoice.v1";

    private const string NoFiscalValue = "La prefactura es un resumen del cobro y no tiene valor fiscal.";

    private const string Personal = "El enlace es personal: no lo compartas.";

    public static EmailMessage Render(ProjectPreInvoiceEmailInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var subject = $"{input.TenantName} te envía la prefactura {input.Number}";
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.ReplaceLineEndings("\n");
        var url = input.Url?.AbsoluteUri;
        var contact = $"Para aceptarla o pedir cambios, comunícate con {input.TenantName}.";

        var textBody =
            $"Hola,\n\n" +
            $"{input.TenantName} te envía la prefactura {input.Number} del proyecto «{input.ProjectName}» por {input.Total}.\n\n" +
            $"Concepto: {input.Concept}\n\n" +
            (note is null ? string.Empty : $"{note}\n\n") +
            $"Cuenta para la transferencia:\n" +
            $"Banco: {input.BankName}\n" +
            $"Número: {input.AccountNumber}\n" +
            $"Moneda: {input.AccountCurrency}\n\n" +
            (url is null ? $"{contact}\n\n" : $"Revísala y respóndela en este enlace:\n\n{url}\n\n{Personal}\n\n") +
            $"{NoFiscalValue}\n";

        var htmlBody =
            $"<p>Hola,</p>" +
            $"<p>{Html(input.TenantName)} {Html("te envía la prefactura")} <strong>{Html(input.Number)}</strong> del proyecto " +
            $"«{Html(input.ProjectName)}» por <strong>{Html(input.Total)}</strong>.</p>" +
            $"<p>Concepto: {Html(input.Concept)}</p>" +
            (note is null ? string.Empty : $"<p>{Html(note).Replace("\n", "<br>", StringComparison.Ordinal)}</p>") +
            $"<p>Cuenta para la transferencia:<br>" +
            $"Banco: {Html(input.BankName)}<br>" +
            $"{Html("Número:")} {Html(input.AccountNumber)}<br>" +
            $"Moneda: {Html(input.AccountCurrency)}</p>" +
            (url is null
                ? $"<p>{Html(contact)}</p>"
                : $"<p><a href=\"{Html(url)}\">{Html("Revisa y responde la prefactura")}</a></p>" +
                  $"<p>{Html("Si el enlace no abre, copia esta dirección en tu navegador:")} {Html(url)}</p>" +
                  $"<p>{Html(Personal)}</p>") +
            $"<p>{Html(NoFiscalValue)}</p>";

        return new EmailMessage(input.ToAddress, subject, htmlBody, textBody);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
