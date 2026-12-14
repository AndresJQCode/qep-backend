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

    private static readonly PayrollActor Reviewer = new(Guid.CreateVersion7(), "Laura Gómez");

    private static readonly DateTimeOffset Reviewed = Created.AddDays(1);

    [Fact]
    public void ApprovingAPendingRequestApprovesIt()
    {
        var request = Create();
        var vacationId = VacationId.New();

        request.Approve(vacationId, Reviewer, Guid.CreateVersion7(), Reviewed);

        Assert.Equal(LeaveRequestStatus.Approved, request.Status);
        Assert.Equal(vacationId, request.VacationId);
        Assert.Equal(Reviewer.SubjectId, request.ReviewedBy);
        Assert.Equal("Laura Gómez", request.ReviewedByName);
        Assert.Equal(Reviewed, request.ReviewedAt);
        Assert.Equal(2L, request.Version);
        Assert.Equal(Reviewed, request.UpdatedAt);
    }

    [Fact]
    public void ApprovingYourOwnRequestThrowsSelfApproval()
    {
        var request = Create();

        var exception = Assert.Throws<PayrollDomainException>(
            () => request.Approve(VacationId.New(), Reviewer, request.EmployeeId, Reviewed));

        Assert.Equal("payroll.request.self_approval", exception.Code);
        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Null(request.VacationId);
        Assert.Null(request.ReviewedAt);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void ApprovingWithoutAFileOfYourOwnIsAllowed()
    {
        var request = Create();

        request.Approve(VacationId.New(), Reviewer, reviewerEmployeeId: null, Reviewed);

        Assert.Equal(LeaveRequestStatus.Approved, request.Status);
    }

    [Theory]
    [InlineData(LeaveRequestStatus.Cancelled)]
    [InlineData(LeaveRequestStatus.Approved)]
    [InlineData(LeaveRequestStatus.Rejected)]
    public void ApprovingOrRejectingANonPendingRequestThrowsNotPending(LeaveRequestStatus status)
    {
        var request = InStatus(status);
        var version = request.Version;

        var approving = Assert.Throws<PayrollDomainException>(
            () => request.Approve(VacationId.New(), Reviewer, null, Reviewed));
        var rejecting = Assert.Throws<PayrollDomainException>(() => request.Reject("Tarde", Reviewer, Reviewed));

        Assert.Equal("payroll.request.not_pending", approving.Code);
        Assert.Equal("payroll.request.not_pending", rejecting.Code);
        Assert.Equal(status, request.Status);
        Assert.Equal(version, request.Version);
    }

    [Fact]
    public void RejectingStoresTheTrimmedReason()
    {
        var request = Create();

        request.Reject("  Cierre de inventario  ", Reviewer, Reviewed);

        Assert.Equal(LeaveRequestStatus.Rejected, request.Status);
        Assert.Equal("Cierre de inventario", request.RejectionReason);
        Assert.Equal(Reviewer.SubjectId, request.ReviewedBy);
        Assert.Equal("Laura Gómez", request.ReviewedByName);
        Assert.Equal(Reviewed, request.ReviewedAt);
        Assert.Equal(2L, request.Version);
        Assert.Equal(Reviewed, request.UpdatedAt);
    }

    public static TheoryData<string> InvalidReasons => new() { "", "   ", new string('a', 501) };

    [Theory]
    [MemberData(nameof(InvalidReasons))]
    public void RejectingWithoutAValidReasonThrows(string reason)
    {
        var request = Create();

        Assert.ThrowsAny<ArgumentException>(() => request.Reject(reason, Reviewer, Reviewed));

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void AnnullingAnApprovedRequestAnnulsIt()
    {
        var request = InStatus(LeaveRequestStatus.Approved);
        var annuller = new PayrollActor(Guid.CreateVersion7(), "Carlos Ruiz");
        var later = Reviewed.AddDays(1);

        request.Annul(annuller, later);

        Assert.Equal(LeaveRequestStatus.Annulled, request.Status);
        Assert.Null(request.VacationId);
        Assert.Equal(annuller.SubjectId, request.AnnulledBy);
        Assert.Equal("Carlos Ruiz", request.AnnulledByName);
        Assert.Equal(later, request.AnnulledAt);
        Assert.Equal(Reviewer.SubjectId, request.ReviewedBy);
        Assert.Equal("Laura Gómez", request.ReviewedByName);
        Assert.Equal(Reviewed, request.ReviewedAt);
        Assert.Equal(3L, request.Version);
        Assert.Equal(later, request.UpdatedAt);
    }

    [Theory]
    [InlineData(LeaveRequestStatus.Pending)]
    [InlineData(LeaveRequestStatus.Rejected)]
    [InlineData(LeaveRequestStatus.Cancelled)]
    public void AnnullingANonApprovedRequestThrowsNotApproved(LeaveRequestStatus status)
    {
        var request = InStatus(status);
        var version = request.Version;

        var exception = Assert.Throws<PayrollDomainException>(() => request.Annul(Reviewer, Reviewed));

        Assert.Equal("payroll.request.not_approved", exception.Code);
        Assert.Equal(status, request.Status);
        Assert.Equal(version, request.Version);
    }

    [Fact]
    public void OnlyAPendingRequestOfSomeoneElseCanBeApprovedBy()
    {
        var request = Create();
        var other = Guid.CreateVersion7();

        Assert.True(request.CanBeApprovedBy(other));
        Assert.True(request.CanBeApprovedBy(null));
        Assert.False(request.CanBeApprovedBy(request.EmployeeId));

        request.Approve(VacationId.New(), Reviewer, other, Reviewed);

        Assert.False(request.CanBeApprovedBy(other));
    }

    private static readonly Guid AttachmentId = Guid.CreateVersion7();

    private static LeaveRequest CreateAbsence(
        LeaveRequestType type = LeaveRequestType.GeneralIllness,
        LeaveAttachment? attachment = null,
        bool isExtension = false,
        bool withoutAttachment = false) =>
        LeaveRequest.CreateAbsence(
            LeaveRequestId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), type,
            new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16), isExtension,
            withoutAttachment ? null : attachment ?? new LeaveAttachment(AttachmentId, "incapacidad-eps.pdf"),
            null, Created);

    [Fact]
    public void CreatingAnIllnessWithItsAttachmentLeavesItPending()
    {
        var request = CreateAbsence();

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(LeaveRequestType.GeneralIllness, request.Type);
        Assert.Equal(3, request.Days);
        Assert.False(request.ExceedsBalance);
        Assert.Equal(AttachmentId, request.AttachmentFileId);
        Assert.Equal("incapacidad-eps.pdf", request.AttachmentFileName);
        Assert.False(request.IsExtension);
        Assert.Null(request.AbsenceId);
        Assert.Equal(1L, request.Version);
    }

    [Theory]
    [InlineData(LeaveRequestType.GeneralIllness)]
    [InlineData(LeaveRequestType.WorkAccident)]
    [InlineData(LeaveRequestType.Maternity)]
    [InlineData(LeaveRequestType.Paternity)]
    public void CreatingWithoutTheRequiredAttachmentThrowsAttachmentRequired(LeaveRequestType type)
    {
        var exception = Assert.Throws<PayrollDomainException>(() => CreateAbsence(type, withoutAttachment: true));

        Assert.Equal("payroll.request.attachment_required", exception.Code);
        Assert.Equal(["fileId"], exception.FieldErrors.Keys);
        Assert.DoesNotContain(type.ToString(), exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(LeaveRequestType.PaidLeave)]
    [InlineData(LeaveRequestType.UnpaidLeave)]
    public void ALeaveWithoutAttachmentIsAllowed(LeaveRequestType type)
    {
        var request = CreateAbsence(type, withoutAttachment: true);

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Null(request.AttachmentFileId);
        Assert.Null(request.AttachmentFileName);
    }

    [Fact]
    public void AnExtensionOfAPaidLeaveIsRejected() =>
        Assert.Throws<ArgumentException>(() => CreateAbsence(LeaveRequestType.PaidLeave, isExtension: true));

    [Fact]
    public void CreateAbsenceRejectsAVacation() =>
        Assert.Throws<ArgumentException>(() => CreateAbsence(LeaveRequestType.Vacation));

    [Fact]
    public void ALongerFileNameThanStorageAllowsIsRejected() =>
        Assert.Throws<ArgumentException>(() => new LeaveAttachment(AttachmentId, new string('a', 261)));

    [Fact]
    public void ApprovingAnIllnessSetsItsAbsence()
    {
        var request = CreateAbsence();
        var absenceId = AbsenceId.New();

        request.ApproveAbsence(absenceId, Reviewer, Guid.CreateVersion7(), Reviewed);

        Assert.Equal(LeaveRequestStatus.Approved, request.Status);
        Assert.Equal(absenceId, request.AbsenceId);
        Assert.Null(request.VacationId);
        Assert.Equal(Reviewer.SubjectId, request.ReviewedBy);
        Assert.Equal("Laura Gómez", request.ReviewedByName);
        Assert.Equal(Reviewed, request.ReviewedAt);
        Assert.Equal(2L, request.Version);
    }

    [Fact]
    public void ApprovingYourOwnIllnessThrowsSelfApproval()
    {
        var request = CreateAbsence();

        var exception = Assert.Throws<PayrollDomainException>(
            () => request.ApproveAbsence(AbsenceId.New(), Reviewer, request.EmployeeId, Reviewed));

        Assert.Equal("payroll.request.self_approval", exception.Code);
        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Null(request.AbsenceId);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void ApprovingAVacationAsAnAbsenceOrTheOtherWayThrows()
    {
        var vacation = Create();
        var illness = CreateAbsence();

        Assert.Throws<InvalidOperationException>(
            () => vacation.ApproveAbsence(AbsenceId.New(), Reviewer, null, Reviewed));
        Assert.Throws<InvalidOperationException>(
            () => illness.Approve(VacationId.New(), Reviewer, null, Reviewed));

        Assert.Equal(LeaveRequestStatus.Pending, vacation.Status);
        Assert.Equal(LeaveRequestStatus.Pending, illness.Status);
    }

    [Fact]
    public void AnnullingAnApprovedIllnessClearsItsAbsence()
    {
        var request = CreateAbsence();
        request.ApproveAbsence(AbsenceId.New(), Reviewer, null, Reviewed);

        request.Annul(Reviewer, Reviewed.AddDays(1));

        Assert.Equal(LeaveRequestStatus.Annulled, request.Status);
        Assert.Null(request.AbsenceId);
        Assert.Equal(3L, request.Version);
    }

    private static LeaveRequest InStatus(LeaveRequestStatus status)
    {
        var request = Create();
        switch (status)
        {
            case LeaveRequestStatus.Approved:
                request.Approve(VacationId.New(), Reviewer, null, Reviewed);
                break;
            case LeaveRequestStatus.Rejected:
                request.Reject("Sin cupo", Reviewer, Reviewed);
                break;
            case LeaveRequestStatus.Cancelled:
                request.Cancel(Reviewed);
                break;
        }

        return request;
    }

    private static LeaveRequest CreateCompensation(decimal days, decimal compensable = 11.25m) =>
        LeaveRequest.CreateCompensation(
            LeaveRequestId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            new DateOnly(2026, 12, 13), days, compensable, "Viaje familiar", Created);

    [Theory]
    [InlineData(22.5, 0, 0, 11.25)]
    [InlineData(22.5, 0, 6, 5.25)]
    [InlineData(11.25, 0, 0, 5.62)]
    [InlineData(12, 0, 0, 6)]
    [InlineData(-3, 0, 0, 0)]
    [InlineData(10, 0, 8, 0)]
    [InlineData(15, 15, 0, 0)]
    [InlineData(22.5, 5, 0, 11.25)]
    [InlineData(22.5, 15, 0, 7.5)]
    [InlineData(22.5, 15, 6, 1.5)]
    [InlineData(22.5, 25, 0, 0)]
    public void TheCompensableDaysAreHalfTheAvailableCappedByWhatThePendingLeave(
        double available, double pendingEnjoyed, double pendingCompensated, double expected) =>
        Assert.Equal(
            (decimal)expected,
            LeaveRequest.CompensableDays((decimal)available, (decimal)pendingEnjoyed, (decimal)pendingCompensated));

    [Fact]
    public void RequestingUpToTheCompensableDaysLeavesItPending()
    {
        var request = CreateCompensation(11.25m);

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(LeaveRequestType.CompensatedVacation, request.Type);
        Assert.Equal(new DateOnly(2026, 12, 13), request.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 13), request.EndDate);
        Assert.Equal(0, request.Days);
        Assert.Equal(11.25m, request.CompensatedDays);
        Assert.False(request.ExceedsBalance);
        Assert.False(request.IsExtension);
        Assert.Null(request.AttachmentFileId);
        Assert.Equal("Viaje familiar", request.Notes);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void RequestingMoreThanTheCompensableDaysThrowsExceedsHalf()
    {
        var exception = Assert.Throws<PayrollDomainException>(() => CreateCompensation(11.26m));

        Assert.Equal("payroll.request.compensation_exceeds_half", exception.Code);
        Assert.Equal(["compensatedDays"], exception.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(360.01)]
    [InlineData(1.234)]
    public void CompensatedDaysOutOfShapeAreRejected(double days) =>
        Assert.ThrowsAny<ArgumentException>(() => CreateCompensation((decimal)days, compensable: 500m));

    [Fact]
    public void APendingCompensationTakesNoDays() =>
        Assert.False(CreateCompensation(6m).Overlaps(new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 13)));

    [Theory]
    [InlineData(0.5, "El saldo ya no alcanza para pagar estos días: hoy se puede compensar hasta 0,25 días.")]
    [InlineData(22.49, "El saldo ya no alcanza para pagar estos días: hoy se puede compensar hasta 11,24 días.")]
    [InlineData(-3, "El saldo ya no alcanza para pagar estos días: hoy se puede compensar hasta 0 días.")]
    public void ApprovingACompensationThatNoLongerFitsThrowsExceedsHalf(double available, string message)
    {
        var request = CreateCompensation(11.25m);

        var exception = Assert.Throws<PayrollDomainException>(() => request.EnsureCompensableOnApproval((decimal)available));

        Assert.Equal("payroll.request.compensation_exceeds_half", exception.Code);
        Assert.Equal(message, exception.Message);
        Assert.Empty(exception.FieldErrors);
        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void ApprovingACompensationThatStillFitsPasses()
    {
        var request = CreateCompensation(11.25m);

        request.EnsureCompensableOnApproval(22.5m);

        Assert.Equal(LeaveRequestStatus.Pending, request.Status);
        Assert.Equal(1L, request.Version);
    }

    [Fact]
    public void ApprovingAndAnnullingACompensationKeepsItsVacation()
    {
        var request = CreateCompensation(6m);
        var vacationId = VacationId.New();

        request.Approve(vacationId, Reviewer, Guid.CreateVersion7(), Reviewed);

        Assert.Equal(LeaveRequestStatus.Approved, request.Status);
        Assert.Equal(vacationId, request.VacationId);
        Assert.Equal(2L, request.Version);

        request.Annul(Reviewer, Reviewed.AddDays(1));

        Assert.Equal(LeaveRequestStatus.Annulled, request.Status);
        Assert.Null(request.VacationId);
        Assert.Equal(3L, request.Version);
    }
}
