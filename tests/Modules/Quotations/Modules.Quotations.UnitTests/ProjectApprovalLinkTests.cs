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
