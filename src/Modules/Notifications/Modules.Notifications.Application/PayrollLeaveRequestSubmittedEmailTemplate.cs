using System.Net;

namespace Modules.Notifications.Application;

/// <summary>
/// Spec Payroll 2026-12-14: the email that tells an approver (whoever holds <c>payroll.request.manage</c>) that an employee sent a leave
/// request. It names the employee, the dates and a link to the request, and never its type, its notes or any health data: the event does not
/// carry them. The name comes from a person, so the HTML body encodes it. Tutea, like every text the product sends.
/// </summary>
public static class PayrollLeaveRequestSubmittedEmailTemplate
{
    public const string TemplateRef = "payroll.leave-request-submitted.v1";

    public static EmailMessage Render(
        string recipientAddress, string employeeName, DateOnly startDate, DateOnly endDate, string link, EmailRegionalFormat format)
    {
        var from = format.Date(startDate);
        var to = format.Date(endDate);
        var subject = $"Nueva solicitud de {employeeName}";

        var textBody = $"Hola,\n\n{employeeName} envió una solicitud del {from} al {to}. Revísala en QEP: {link}\n";
        var htmlBody =
            "<p>Hola,</p>" +
            $"<p>{Html(employeeName)} envió una solicitud del {from} al {to}.</p>" +
            $"<p>Revísala en QEP: <a href=\"{Html(link)}\">{Html(link)}</a></p>";

        return new EmailMessage(recipientAddress, subject, htmlBody, textBody);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
