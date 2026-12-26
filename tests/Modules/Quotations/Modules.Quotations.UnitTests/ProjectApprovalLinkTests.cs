using BuildingBlocks.Domain;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El enlace de aprobación (spec 2026-12-15 de envío, D-2): abre sólo la versión enviada para la que se emitió, y lo que cambie
/// la versión o el estado de la cotización lo cierra sin tocar su fila.
/// </summary>
public sealed class ProjectApprovalLinkTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Hash = [1, 2, 3];

    private static Quotation NewQuotation(Guid? tenantId = null) =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), tenantId ?? TenantId, "QUO-2026-0001", Guid.CreateVersion7(), Lead,
            new ProjectPlanHeader("Portal", "Un portal", Guid.CreateVersion7(), new DateOnly(2027, 2, 1)),
            "COP", false, [], Lead, Now);

    private static void Seed(Quotation quotation, QuotationStatus status, long version)
    {
        typeof(Quotation).GetProperty(nameof(Quotation.Status))!.SetValue(quotation, status);
        typeof(Quotation).GetProperty(nameof(Quotation.Version))!.SetValue(quotation, version);
    }

    // La cotización tal como la deja el envío: Sent y en la versión con que se emitió el enlace.
    private static (Quotation Quotation, ProjectApprovalLink Link) SentWithItsLink()
    {
        var quotation = NewQuotation();
        Seed(quotation, QuotationStatus.Sent, 7);
        return (quotation, ProjectApprovalLink.Issue(TenantId, quotation.Id, Hash, quotation.Version, Now));
    }

    [Fact]
    public void ALinkOpensOnlyTheSentVersionItWasIssuedFor()
    {
        var (quotation, link) = SentWithItsLink();

        Assert.True(link.IsOpenFor(quotation));
        Assert.False(link.Approved(quotation));
        Assert.Equal(7, link.QuotationVersion);
        Assert.Equal(Hash, link.TokenHash);
        Assert.Equal(Now, link.CreatedAt);

        Seed(quotation, QuotationStatus.Sent, 8);
        Assert.False(link.IsOpenFor(quotation));

        foreach (var status in new[]
                 {
                     QuotationStatus.Draft, QuotationStatus.Voided, QuotationStatus.Expired, QuotationStatus.Approved,
                     QuotationStatus.Converted
                 })
        {
            Seed(quotation, status, 7);
            Assert.False(link.IsOpenFor(quotation), status.ToString());
        }
    }

    [Fact]
    public void ARevokedLinkIsClosedEvenOnTheSameVersion()
    {
        var (quotation, link) = SentWithItsLink();

        link.Revoke(Now.AddMinutes(1));

        Assert.False(link.IsOpenFor(quotation));
    }

    // Una enviada de verdad (con precio), que es la que se puede editar, reenviar y contestar.
    private static (Quotation Quotation, ProjectApprovalLink Link) RealSentWithItsLink()
    {
        var quotation = ProjectClientResponseTests.Sent();
        return (quotation, ProjectApprovalLink.Issue(quotation.TenantId, quotation.Id, Hash, quotation.Version, Now));
    }

    private static void Edit(Quotation quotation) =>
        quotation.UpdateProjectPlanHeader(
            new ProjectPlanHeader("Portal", "Otro pedido", Guid.CreateVersion7(), null),
            Lead, Lead, Now.AddDays(1), tasksAvailable: true);

    [Fact]
    public void AskingForChangesKeepsTheLinkOpenOnTheNewVersion()
    {
        var (quotation, link) = RealSentWithItsLink();
        quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Menos", link.Id, Now.AddDays(1));
        Assert.False(link.IsOpenFor(quotation));

        link.KeepOpenFor(quotation);

        Assert.True(link.IsOpenFor(quotation));
        Assert.Equal(quotation.Version, link.QuotationVersion);
        Edit(quotation);
        Assert.False(link.IsOpenFor(quotation));

        var (sent, revoked) = RealSentWithItsLink();
        revoked.Revoke(Now);
        Assert.Throws<InvalidOperationException>(() => revoked.KeepOpenFor(sent));
        var (approved, used) = RealSentWithItsLink();
        used.MarkApproved(Now);
        Assert.Throws<InvalidOperationException>(() => used.KeepOpenFor(approved));
        var (other, _) = RealSentWithItsLink();
        var (_, mine) = RealSentWithItsLink();
        Assert.Throws<InvalidOperationException>(() => mine.KeepOpenFor(other));
        var (voided, ofVoided) = RealSentWithItsLink();
        voided.Void(Lead, Now.AddDays(1));
        Assert.Throws<InvalidOperationException>(() => ofVoided.KeepOpenFor(voided));
    }

    [Fact]
    public void ALinkCountsItsChangeRequestsUpToTwenty()
    {
        var (quotation, link) = RealSentWithItsLink();
        Assert.Equal(0, link.ChangeRequestCount);

        for (var request = 1; request <= 20; request++)
        {
            Assert.True(link.HasRoomForChanges());
            quotation.RecordProjectClientResponse(
                ProjectClientAnswer.ChangesRequested, $"Cambio {request}", link.Id, Now.AddDays(1));
            link.KeepOpenFor(quotation);
        }

        Assert.Equal(20, link.ChangeRequestCount);
        Assert.False(link.HasRoomForChanges());
        Assert.True(link.IsOpenFor(quotation));

        var lastVersion = link.QuotationVersion;
        quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Uno más", link.Id, Now.AddDays(1));
        Assert.Throws<InvalidOperationException>(() => link.KeepOpenFor(quotation));

        Assert.Equal(20, link.ChangeRequestCount);
        Assert.Equal(lastVersion, link.QuotationVersion);
    }

    [Fact]
    public void RejectingClosesTheLinkAndOnlyThatLinkShowsIt()
    {
        static (Quotation Quotation, ProjectApprovalLink Link) Rejected()
        {
            var (quotation, link) = RealSentWithItsLink();
            quotation.RecordProjectClientResponse(ProjectClientAnswer.Rejected, null, link.Id, Now.AddDays(1));
            return (quotation, link);
        }

        var (quotation, link) = Rejected();
        var another = ProjectApprovalLink.Issue(quotation.TenantId, quotation.Id, [9, 9], link.QuotationVersion, Now);

        Assert.False(link.IsOpenFor(quotation));
        Assert.True(link.Rejected(quotation));
        Assert.False(another.Rejected(quotation));

        var (edited, ofEdited) = Rejected();
        Edit(edited);
        var (resent, ofResent) = Rejected();
        resent.SendProject(Lead, Now.AddDays(2));
        var (expired, ofExpired) = Rejected();
        expired.Expire(Now.AddDays(2));
        Assert.False(ofEdited.Rejected(edited));
        Assert.False(ofResent.Rejected(resent));
        Assert.False(ofExpired.Rejected(expired));

        var (asked, ofAsked) = RealSentWithItsLink();
        asked.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Menos", ofAsked.Id, Now.AddDays(1));
        Assert.False(ofAsked.Rejected(asked));
    }

    [Fact]
    public void ALinkOfAnotherQuotationOrTenantIsNeverOpen()
    {
        var (quotation, link) = SentWithItsLink();
        var other = NewQuotation();
        Seed(other, QuotationStatus.Sent, 7);
        var foreign = NewQuotation(Guid.CreateVersion7());
        Seed(foreign, QuotationStatus.Sent, 7);

        Assert.True(link.IsOpenFor(quotation));
        Assert.False(link.IsOpenFor(other));
        Assert.False(link.IsOpenFor(foreign));
    }

    [Fact]
    public void TheLinkThatApprovedKeepsShowingTheApproval()
    {
        var (quotation, link) = SentWithItsLink();
        var another = ProjectApprovalLink.Issue(TenantId, quotation.Id, [9, 9], 7, Now);

        link.MarkApproved(Now.AddMinutes(5));
        Seed(quotation, QuotationStatus.Approved, 8);

        Assert.True(link.Approved(quotation));
        Assert.False(link.IsOpenFor(quotation));
        Assert.Equal(Now.AddMinutes(5), link.ApprovedAt);
        Assert.False(another.Approved(quotation));
        Assert.False(another.IsOpenFor(quotation));
    }

    [Fact]
    public void ALinkDoesNotShowAnApprovalThatAnotherPathMade()
    {
        var (quotation, link) = SentWithItsLink();

        // Aprobada a mano: el enlace no la aprobó, así que no la muestra ni abre.
        Seed(quotation, QuotationStatus.Approved, 8);

        Assert.False(link.Approved(quotation));
        Assert.False(link.IsOpenFor(quotation));
    }

    // Spec 796: un envío nuevo entra al seguimiento y todavía nadie lo abrió.
    [Fact]
    public void ANewLinkIsFollowedAndNobodyHasOpenedIt()
    {
        var (_, link) = SentWithItsLink();

        Assert.True(link.FollowUp);
        Assert.Equal(
            (null, null, null, null),
            (link.FirstViewedAt, link.LastViewedAt, link.AwaitingReplyNotifiedAt, link.ExpiringNotifiedAt));
    }

    [Fact]
    public void RevokingIsIdempotentAndNeverReopens()
    {
        var (quotation, link) = SentWithItsLink();

        link.Revoke(Now.AddMinutes(1));
        link.Revoke(Now.AddMinutes(9));

        Assert.Equal(Now.AddMinutes(1), link.RevokedAt);
        Assert.False(link.IsOpenFor(quotation));
    }
}
