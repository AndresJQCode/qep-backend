using BuildingBlocks.Domain;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La respuesta del cliente desde el enlace de aprobación (spec 792): pide cambios o rechaza. Se prueba sobre una cotización de
/// proyecto enviada de verdad, con su precio y sus totales.
/// </summary>
public sealed class ProjectClientResponseTests
{
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly Guid LinkId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SentAt = Now.AddHours(1);
    private static readonly DateTimeOffset AnsweredAt = Now.AddHours(2);

    // El prototipo en «lista»: precio 40/30/30, empresa que cobra IVA en pesos y vigencia.
    internal static Quotation Ready(IReadOnlyList<int?>? durations = null, ProjectClientViewSettings? view = null)
    {
        var prices = new ProjectPricingFixtures();
        var quotation = prices.UnpricedQuotation(durations);
        var account = new QuotationBillingAccount
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = null,
            AccountNumber = null,
            Currency = "COP",
            Country = "CO",
            ChargesVat = true
        };
        quotation.ApplyProjectPricing(
            prices.Edit(
            [
                ProjectPricingFixtures.Percent("Al aprobar", 40m),
                ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, prices.Build),
                ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
            ]),
            account,
            new DateOnly(2027, 1, 15),
            MunicipalContext.None,
            prices.ServiceTypes,
            Lead,
            Now);
        quotation.MarkProjectReady(Lead, Now);
        if (view is not null)
        {
            quotation.SetProjectClientView(view, Lead, Now);
        }

        return quotation;
    }

    internal static Quotation Sent(IReadOnlyList<int?>? durations = null, ProjectClientViewSettings? view = null)
    {
        var quotation = Ready(durations, view);
        quotation.SendProject(Lead, SentAt);
        return quotation;
    }

    [Fact]
    public void AResponseIsKeptTrimmedAndRaisesTheVersionOnce()
    {
        var quotation = Sent();
        var (version, total, updatedBy) = (quotation.Version, quotation.Total, quotation.UpdatedBy);

        quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "  Quitar la app móvil\n ", LinkId, AnsweredAt);

        Assert.Equal(
            new ProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Quitar la app móvil", AnsweredAt, LinkId),
            quotation.ProjectClientResponse);
        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(version + 1, quotation.Version);
        Assert.Equal((total, updatedBy, AnsweredAt), (quotation.Total, quotation.UpdatedBy, quotation.UpdatedAt));

        var other = Guid.CreateVersion7();
        quotation.RecordProjectClientResponse(ProjectClientAnswer.Rejected, "   ", other, AnsweredAt.AddMinutes(1));

        Assert.Equal(
            new ProjectClientResponse(ProjectClientAnswer.Rejected, null, AnsweredAt.AddMinutes(1), other),
            quotation.ProjectClientResponse);
        Assert.Equal(version + 2, quotation.Version);
    }

    private static Quotation AskedForChanges()
    {
        var quotation = Sent();
        quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Quitar la app móvil", LinkId, AnsweredAt);
        return quotation;
    }

    private static void EditHeader(Quotation quotation) =>
        quotation.UpdateProjectPlanHeader(
            new ProjectPlanHeader("Portal de pacientes", "Otro pedido", Guid.CreateVersion7(), null),
            Lead, Lead, AnsweredAt.AddMinutes(1), tasksAvailable: true);

    [Fact]
    public void EditingResendingOrApprovingLeavesNoActiveResponse()
    {
        var edited = AskedForChanges();
        var resent = AskedForChanges();
        var approved = AskedForChanges();
        Assert.Equal("Quitar la app móvil", edited.ActiveProjectClientResponse()?.Comment);

        EditHeader(edited);
        resent.SendProject(Lead, AnsweredAt.AddMinutes(1));
        approved.ApproveProject(
            new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, AnsweredAt.AddMinutes(1));

        Assert.Null(edited.ActiveProjectClientResponse());
        Assert.Null(edited.ProjectClientResponse);
        Assert.Null(resent.ActiveProjectClientResponse());
        Assert.Null(approved.ActiveProjectClientResponse());
    }

    [Fact]
    public void ARejectedResendBringsTheResponseBack()
    {
        var quotation = AskedForChanges();
        var response = quotation.ActiveProjectClientResponse();

        var undo = quotation.SendProject(Lead, AnsweredAt.AddMinutes(1));
        quotation.RevertProjectSend(undo, AnsweredAt.AddMinutes(2));

        Assert.NotNull(response);
        Assert.Equal(response, quotation.ActiveProjectClientResponse());
    }

    [Fact]
    public void VoidingExpiringOrReassigningTheEstimatorKeepsIt()
    {
        var voided = AskedForChanges();
        var expired = AskedForChanges();
        var reassigned = AskedForChanges();

        voided.Void(Lead, AnsweredAt.AddMinutes(1));
        expired.Expire(AnsweredAt.AddMinutes(1));
        Assert.True(reassigned.ReassignEstimator(new MemberId(Guid.CreateVersion7()), AnsweredAt.AddMinutes(1)));

        foreach (var quotation in new[] { voided, expired, reassigned })
        {
            Assert.Equal("Quitar la app móvil", quotation.ActiveProjectClientResponse()?.Comment);
        }
    }

    [Fact]
    public void OnlyASentQuotationTakesAResponse()
    {
        var draft = Ready();
        var approved = Sent();
        approved.ApproveProject(new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, AnsweredAt);
        var voided = Sent();
        voided.Void(Lead, AnsweredAt);
        var expired = Sent();
        expired.Expire(AnsweredAt);

        foreach (var quotation in new[] { draft, approved, voided, expired })
        {
            var version = quotation.Version;

            var error = Assert.Throws<QuotationsDomainException>(() => quotation.RecordProjectClientResponse(
                ProjectClientAnswer.Rejected, "No", LinkId, AnsweredAt));

            Assert.Equal("quotation.quotation.not_sent", error.Code);
            Assert.Null(quotation.ProjectClientResponse);
            Assert.Equal(version, quotation.Version);
        }

        var sent = Sent();
        foreach (var (answer, comment) in new[]
                 {
                     (ProjectClientAnswer.ChangesRequested, (string?)null),
                     (ProjectClientAnswer.ChangesRequested, "   "),
                     (ProjectClientAnswer.ChangesRequested, new string('a', 2001)),
                     (ProjectClientAnswer.Rejected, new string('a', 2001))
                 })
        {
            Assert.Throws<ArgumentException>(() => sent.RecordProjectClientResponse(answer, comment, LinkId, AnsweredAt));
        }

        Assert.Null(sent.ProjectClientResponse);
        sent.RecordProjectClientResponse(ProjectClientAnswer.Rejected, $" {new string('a', 2000)} ", LinkId, AnsweredAt);
        Assert.Equal(2000, sent.ProjectClientResponse!.Comment!.Length);
    }
}
