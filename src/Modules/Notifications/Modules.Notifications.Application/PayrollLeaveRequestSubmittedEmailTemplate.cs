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

    /// <param name="compensatedDays">Only a request to be paid in money carries it. It has no dates of its own (the ones it keeps are
    /// the day it was asked), so the email names the days and never the range.</param>
    public static EmailMessage Render(
        string recipientAddress,
        string employeeName,
        DateOnly startDate,
        DateOnly endDate,
        string link,
        EmailRegionalFormat format,
        decimal? compensatedDays = null)
    {
        var subject = $"Nueva solicitud de {employeeName}";
        var what = compensatedDays is { } days
            ? $"para compensar en dinero {days.ToString("0.##", format.Numbers)} días de vacaciones"
            : $"del {format.Date(startDate)} al {format.Date(endDate)}";

        var textBody = $"Hola,\n\n{employeeName} envió una solicitud {what}. Revísala en QEP: {link}\n";
        var htmlBody =
            "<p>Hola,</p>" +
            $"<p>{Html(employeeName)} envió una solicitud {what}.</p>" +
            $"<p>Revísala en QEP: <a href=\"{Html(link)}\">{Html(link)}</a></p>";

        return new EmailMessage(recipientAddress, subject, htmlBody, textBody);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
