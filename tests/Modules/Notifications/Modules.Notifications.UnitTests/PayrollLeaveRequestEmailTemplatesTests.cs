using Modules.Notifications.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-14: the two emails of a leave request. They name the dates and a link, never the type of the request or anything
/// about health, and the texts that come from people are encoded in the HTML.</summary>
public sealed class PayrollLeaveRequestEmailTemplatesTests
{
    private const string Link = "https://app.qep.co/payroll/my-requests";

    private static readonly EmailRegionalFormat Format = new(
        TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"), "yyyy-MM-dd", System.Globalization.NumberFormatInfo.InvariantInfo);

    private static readonly DateOnly Start = new(2027, 1, 4);
    private static readonly DateOnly End = new(2027, 1, 8);

    private static EmailMessage Submitted(string employeeName = "Ana Pérez") =>
        PayrollLeaveRequestSubmittedEmailTemplate.Render(
            "jefe@example.com", employeeName, Start, End, "https://app.qep.co/hr/requests/01900000-0000-7000-8000-0000000000a1", Format);

    private static EmailMessage Reviewed(PayrollLeaveRequestOutcome outcome, string? reason = null) =>
        PayrollLeaveRequestReviewedEmailTemplate.Render("ana@example.com", outcome, Start, End, reason, Link, Format);

    [Fact]
    public void SubmittedNamesTheEmployeeTheDatesAndTheLink()
    {
        var message = Submitted();

        Assert.Equal("jefe@example.com", message.ToAddress);
        Assert.Equal("Nueva solicitud de Ana Pérez", message.Subject);
        Assert.Contains("del 2027-01-04 al 2027-01-08", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Ana Pérez envió una solicitud", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("https://app.qep.co/hr/requests/01900000-0000-7000-8000-0000000000a1", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("href=\"https://app.qep.co/hr/requests/01900000-0000-7000-8000-0000000000a1\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("del 2027-01-04 al 2027-01-08", message.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PayrollLeaveRequestOutcome.Approved, "Aprobaron tu solicitud", "fue aprobada")]
    [InlineData(PayrollLeaveRequestOutcome.Rejected, "Rechazaron tu solicitud", "fue rechazada")]
    [InlineData(PayrollLeaveRequestOutcome.Annulled, "Anularon tu solicitud", "fue anulada")]
    public void EachOutcomeHasItsSubject(PayrollLeaveRequestOutcome outcome, string subject, string verb)
    {
        var message = Reviewed(outcome, outcome == PayrollLeaveRequestOutcome.Rejected ? "No hay cupo" : null);

        Assert.Equal(subject, message.Subject);
        Assert.Contains("Tu solicitud del 2027-01-04 al 2027-01-08", message.TextBody, StringComparison.Ordinal);
        Assert.Contains(verb, message.TextBody, StringComparison.Ordinal);
        Assert.Contains(Link, message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{Link}\"", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRejectionCarriesTheReasonEncoded()
    {
        var rejected = Reviewed(PayrollLeaveRequestOutcome.Rejected, "Faltan <días>");
        var approved = Reviewed(PayrollLeaveRequestOutcome.Approved);
        var annulled = Reviewed(PayrollLeaveRequestOutcome.Annulled);

        Assert.Contains("Motivo: «Faltan <días>»", rejected.TextBody, StringComparison.Ordinal);
        Assert.Contains("Faltan &lt;d", rejected.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("as&gt;", rejected.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<d", rejected.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Motivo", rejected.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Motivo", approved.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Motivo", annulled.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Motivo", approved.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Motivo", annulled.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ARejectionWithoutReasonOmitsTheReasonSentence()
    {
        var rejected = Reviewed(PayrollLeaveRequestOutcome.Rejected, "  ");

        Assert.DoesNotContain("Motivo", rejected.TextBody, StringComparison.Ordinal);
    }

    // Una compensada guarda la fecha del pedido, no un rango: el correo nombra los días y nunca las fechas.
    [Fact]
    public void ASubmittedCompensationNamesTheDaysAndNotTheRange()
    {
        var message = PayrollLeaveRequestSubmittedEmailTemplate.Render(
            "jefe@example.com", "Ana <b>Pérez</b>", Start, Start, "https://app.qep.co/x", Format, compensatedDays: 4.5m);

        Assert.Contains("Ana <b>Pérez</b> envió una solicitud para compensar en dinero 4.5 días de vacaciones.", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Ana &lt;b&gt;P", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("compensar en dinero 4.5 días de vacaciones.", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("2027-01-04", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("2027-01-04", message.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PayrollLeaveRequestOutcome.Approved, " fue aprobada.")]
    [InlineData(PayrollLeaveRequestOutcome.Rejected, " fue rechazada.")]
    [InlineData(PayrollLeaveRequestOutcome.Annulled, ", que estaba aprobada, fue anulada.")]
    public void AReviewedCompensationNamesTheDaysAndNotTheRange(PayrollLeaveRequestOutcome outcome, string tail)
    {
        var message = PayrollLeaveRequestReviewedEmailTemplate.Render(
            "ana@example.com", outcome, Start, Start, null, Link, Format, compensatedDays: 5m);

        Assert.Contains($"Tu solicitud para compensar en dinero 5 días de vacaciones{tail}", message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"Tu solicitud para compensar en dinero 5 días de vacaciones{tail}", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("2027-01-04", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("2027-01-04", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEmployeeNameIsEncodedInHtml()
    {
        var message = Submitted("Ana <b>Pérez</b>");

        Assert.Contains("Ana <b>Pérez</b> envió", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Ana &lt;b&gt;P", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Pérez</b>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void NoTemplateNamesALeaveType()
    {
        string[] forbidden = ["incapacidad", "licencia", "vacaciones", "maternidad"];
        var messages = new[]
        {
            Submitted(),
            Reviewed(PayrollLeaveRequestOutcome.Approved),
            Reviewed(PayrollLeaveRequestOutcome.Rejected, "No hay cupo"),
            Reviewed(PayrollLeaveRequestOutcome.Annulled),
        };

        foreach (var message in messages)
        {
            foreach (var word in forbidden)
            {
                Assert.DoesNotContain(word, message.Subject, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(word, message.TextBody, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(word, message.HtmlBody, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // The names are the contract with Payroll, which Notifications does not reference: they live in one place.
    [Fact]
    public void TheEventNamesAreTheOnesPayrollWrites()
    {
        Assert.Equal("payroll.leave-request.submitted.v1", PayrollLeaveRequestEvents.Submitted);
        Assert.Equal("payroll.leave-request.reviewed.v1", PayrollLeaveRequestEvents.Reviewed);
    }

    [Fact]
    public void TheTemplateRefsAreVersioned()
    {
        Assert.Equal("payroll.leave-request-submitted.v1", PayrollLeaveRequestSubmittedEmailTemplate.TemplateRef);
        Assert.Equal("payroll.leave-request-reviewed.v1", PayrollLeaveRequestReviewedEmailTemplate.TemplateRef);
    }
}
