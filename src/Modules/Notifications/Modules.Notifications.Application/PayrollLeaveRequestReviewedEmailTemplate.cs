using System.Net;

namespace Modules.Notifications.Application;

/// <summary>How a leave request was answered. Notifications does not reference Payroll, so it keeps its own copy of the three names the
/// event carries in <c>outcome</c>.</summary>
public enum PayrollLeaveRequestOutcome
{
    Approved,
    Rejected,
    Annulled,
}

/// <summary>
/// Spec Payroll 2026-12-14: the email that tells an employee their leave request was approved, rejected or annulled. A rejection carries the
/// reviewer's reason (free text, so the HTML body encodes it). Like the one for the approver it never says the type of the request or
/// anything about health. Tutea, like every text the product sends.
/// </summary>
public static class PayrollLeaveRequestReviewedEmailTemplate
{
    public const string TemplateRef = "payroll.leave-request-reviewed.v1";

    /// <param name="rejectionReason">Only read for <see cref="PayrollLeaveRequestOutcome.Rejected"/>; a blank one leaves the sentence out.</param>
    public static EmailMessage Render(
        string recipientAddress,
        PayrollLeaveRequestOutcome outcome,
        DateOnly startDate,
        DateOnly endDate,
        string? rejectionReason,
        string link,
        EmailRegionalFormat format,
        decimal? compensatedDays = null)
    {
        // A request to be paid in money keeps the day it was asked as its dates, not a range: it names the days instead.
        var what = compensatedDays is { } days
            ? $"para compensar en dinero {days.ToString("0.##", format.Numbers)} días de vacaciones"
            : $"del {format.Date(startDate)} al {format.Date(endDate)}";
        var (subject, lead) = outcome switch
        {
            PayrollLeaveRequestOutcome.Approved => ("Aprobaron tu solicitud", $"Tu solicitud {what} fue aprobada."),
            PayrollLeaveRequestOutcome.Rejected => ("Rechazaron tu solicitud", $"Tu solicitud {what} fue rechazada."),
            PayrollLeaveRequestOutcome.Annulled =>
                ("Anularon tu solicitud", $"Tu solicitud {what}, que estaba aprobada, fue anulada."),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown leave request outcome."),
        };

        var reason = outcome == PayrollLeaveRequestOutcome.Rejected && !string.IsNullOrWhiteSpace(rejectionReason)
            ? rejectionReason.Trim()
            : null;
        var textReason = reason is null ? string.Empty : $" Motivo: «{reason}».";
        var htmlReason = reason is null ? string.Empty : $" Motivo: «{Html(reason)}».";

        var textBody = $"Hola,\n\n{lead}{textReason} Mírala en QEP: {link}\n";
        var htmlBody =
            "<p>Hola,</p>" +
            $"<p>{lead}{htmlReason}</p>" +
            $"<p>Mírala en QEP: <a href=\"{Html(link)}\">{Html(link)}</a></p>";

        return new EmailMessage(recipientAddress, subject, htmlBody, textBody);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
