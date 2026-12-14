using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

public sealed class LeaveRequestTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly DateOnly End = new(2026, 12, 18);

    private static LeaveRequest Create(
        DateOnly? end = null, int days = 5, string? notes = null, bool exceedsBalance = false) =>
        LeaveRequest.CreateVacation(
            LeaveRequestId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Start, end ?? End, days, notes, exceedsBalance, Created);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreatingAVacationRequestLeavesItPending(bool exceedsBalance)
    {
        var request = Create(exceedsBalance: exceedsBalance);

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(LeaveRequestType.Vacation, request.Type);
        Assert.Equal(1L, request.Version);
        Assert.Null(request.RejectionReason);
        Assert.Equal(5, request.Days);
        Assert.Equal(exceedsBalance, request.ExceedsBalance);
    }

    [Theory]
    [InlineData("  Viaje  ", "Viaje")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void TheNotesAreTrimmedAndBlankIsNull(string? notes, string? expected) =>
        Assert.Equal(expected, Create(notes: notes).Notes);

    [Theory]
    [InlineData("2026-12-13", 5, 0)]
    [InlineData("2026-12-18", 0, 0)]
    [InlineData("2026-12-18", 5, 501)]
    public void AnInvalidRequestThrows(string end, int days, int notesLength)
    {
        var endDate = DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture);
        var notes = notesLength == 0 ? null : new string('a', notesLength);

        Assert.ThrowsAny<ArgumentException>(() => Create(endDate, days, notes));
    }

    [Fact]
    public void CancellingAPendingRequestCancelsIt()
    {
        var request = Create();
        var later = Created.AddDays(1);

        request.Cancel(later);

        Assert.Equal(LeaveRequestStatus.Cancelled, request.Status);
        Assert.Equal(2L, request.Version);
        Assert.Equal(later, request.UpdatedAt);
        Assert.Equal(Created, request.CreatedAt);
    }

    [Fact]
    public void CancellingARequestThatIsNotPendingThrowsNotPending()
    {
        var request = Create();
        request.Cancel(Created);

        var exception = Assert.Throws<PayrollDomainException>(() => request.Cancel(Created));

        Assert.Equal("payroll.request.not_pending", exception.Code);
        Assert.Equal(2L, request.Version);
    }

    [Fact]
    public void OnlyAPendingRequestOverlaps()
    {
        var request = Create();

        Assert.True(request.Overlaps(new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 20)));
        Assert.False(request.Overlaps(new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 20)));

        request.Cancel(Created);

        Assert.False(request.Overlaps(Start, End));
    }
}
