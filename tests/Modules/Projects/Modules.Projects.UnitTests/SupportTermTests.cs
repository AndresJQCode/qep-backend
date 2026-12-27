using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El plazo de soporte (tarjeta 806): días cotizados contados desde el cierre, sin reloj.</summary>
public sealed class SupportTermTests
{
    private static readonly DateOnly ClosedOn = new(2026, 12, 26);

    private static SupportTerm Term(int days, DateOnly? closedOn = null) =>
        Assert.IsType<SupportTerm>(SupportTerm.Of(days, ProjectStatus.Closed, closedOn ?? ClosedOn));

    [Theory]
    [InlineData(ProjectStatus.Active)]
    [InlineData(ProjectStatus.Paused)]
    public void BeforeClosingItHasNotStarted(ProjectStatus status)
    {
        var term = Assert.IsType<SupportTerm>(SupportTerm.Of(90, status, null));

        Assert.Equal(90, term.Days);
        Assert.Null(term.EndsOn);
        Assert.Equal(SupportTermStatus.NotStarted, term.StatusOn(ClosedOn));
        Assert.False(term.IsEndingOn(ClosedOn));
    }

    [Fact]
    public void WithoutQuotedDaysThereIsNoTerm()
    {
        Assert.Null(SupportTerm.Of(0, ProjectStatus.Active, null));
        Assert.Null(SupportTerm.Of(0, ProjectStatus.Closed, ClosedOn));
    }

    [Fact]
    public void ACancelledProjectHasNoTerm() => Assert.Null(SupportTerm.Of(90, ProjectStatus.Cancelled, null));

    [Fact]
    public void TheLastDayIsStillActive()
    {
        var term = Term(30);

        Assert.Equal(new DateOnly(2027, 1, 25), term.EndsOn);
        Assert.Equal(SupportTermStatus.Active, term.StatusOn(new DateOnly(2026, 12, 26)));
        Assert.Equal(SupportTermStatus.Active, term.StatusOn(new DateOnly(2027, 1, 25)));
        Assert.Equal(SupportTermStatus.Ended, term.StatusOn(new DateOnly(2027, 1, 26)));
    }

    [Theory]
    [InlineData("2027-01-17", false)]
    [InlineData("2027-01-18", true)]
    [InlineData("2027-01-22", true)]
    [InlineData("2027-01-25", true)]
    [InlineData("2027-01-26", false)]
    public void ItIsEndingFromSevenDaysBefore(string today, bool ending) =>
        Assert.Equal(ending, Term(30).IsEndingOn(DateOnly.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(1, true)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public void AShortTermIsEndingOnTheClosingDay(int days, bool ending) => Assert.Equal(ending, Term(days).IsEndingOn(ClosedOn));

    [Fact]
    public void TheNoticeWindowGoesFromSevenDaysBeforeToTheLastDay() =>
        Assert.Equal(new SupportNoticeWindow(new DateOnly(2027, 1, 18), new DateOnly(2027, 1, 25)), Term(30).NoticeWindow);

    [Fact]
    public void BeforeClosingThereIsNoNoticeWindow() =>
        Assert.Null(Assert.IsType<SupportTerm>(SupportTerm.Of(90, ProjectStatus.Active, null)).NoticeWindow);

    [Fact]
    public void AnAbsurdClosingDateDoesNotFail()
    {
        var term = Term(3, new DateOnly(1, 1, 1));

        Assert.Equal(SupportTermStatus.Ended, term.StatusOn(ClosedOn));
        Assert.False(term.IsEndingOn(ClosedOn));
        Assert.Equal(new SupportNoticeWindow(new DateOnly(1, 1, 1), new DateOnly(1, 1, 4)), term.NoticeWindow);
    }
}
