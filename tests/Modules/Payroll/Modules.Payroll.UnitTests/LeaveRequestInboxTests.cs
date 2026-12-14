using FluentValidation;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>Las vistas de la bandeja (una por pestaña) y el tamaño de página.</summary>
public sealed class LeaveRequestInboxTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutAViewItIsPending(string? view) =>
        Assert.Equal([LeaveRequestStatus.Pending], LeaveRequestInboxViews.StatusesOf(view));

    [Theory]
    [InlineData("Pending", new[] { LeaveRequestStatus.Pending })]
    [InlineData("Approved", new[] { LeaveRequestStatus.Approved })]
    [InlineData("Rejected", new[] { LeaveRequestStatus.Rejected })]
    [InlineData("Cancelled", new[] { LeaveRequestStatus.Cancelled, LeaveRequestStatus.Annulled })]
    public void EachViewGivesItsStatuses(string view, LeaveRequestStatus[] expected) =>
        Assert.Equal(expected, LeaveRequestInboxViews.StatusesOf(view));

    [Theory]
    [InlineData("Annulled")]
    [InlineData("pending")]
    [InlineData("Todas")]
    public void AnUnknownViewIs422OnView(string view)
    {
        var exception = Assert.Throws<ValidationException>(() => LeaveRequestInboxViews.StatusesOf(view));

        Assert.Equal(["view"], exception.Errors.Select(failure => failure.PropertyName));
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(30, 30)]
    [InlineData(500, 100)]
    public void ThePageSizeIsNormalized(int asked, int expected) =>
        Assert.Equal(expected, LeaveRequestInboxPaging.NormalizePageSize(asked));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    public void ThePageIsAtLeastOne(int asked, int expected) =>
        Assert.Equal(expected, LeaveRequestInboxPaging.NormalizePage(asked));
}
