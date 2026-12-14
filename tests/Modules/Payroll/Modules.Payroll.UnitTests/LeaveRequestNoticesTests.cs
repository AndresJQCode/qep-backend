using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>Spec 2026-12-14: who is told of a leave request, with fakes for the three ports of <see cref="LeaveRequestNotices"/>.</summary>
public sealed class LeaveRequestNoticesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LeaveRequest NewRequest() =>
        LeaveRequest.CreateVacation(
            LeaveRequestId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18), 5, null, false, Now);

    private sealed class FakeMembers(params Guid[] approvers) : IPayrollMemberDirectory
    {
        public Task<string?> FindDisplayNameAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> FindMembershipIdAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListUserIdsWithPermissionAsync(
            Guid tenantId, string permission, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(approvers);

        public Task<Guid?> FindActiveUserIdAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeHr(params HrEmployeeName[] names) : IPayrollHrDirectory
    {
        public Task<IReadOnlyList<HrEmployeeName>> ListEmployeeNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HrEmployeeName>>(names);

        public Task<IReadOnlyList<PayrollCompanyRef>> ListActiveCompaniesAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PayrollCompanyRef?> FindCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HrEmployeeSource>> ListEmployeesAsync(
            Guid tenantId, Guid companyId, DateOnly periodStart, DateOnly periodEnd, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<HrEmployeeContracts?> FindEmployeeContractsAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<HrEmployeeContracts?> FindEmployeeContractsByMemberAsync(
            Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> FindEmployeeMemberIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HrPaymentSource>> ListPaymentsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingPublisher : ILeaveRequestNoticePublisher
    {
        public List<LeaveRequestSubmittedNotice> Submitted { get; } = [];

        public void AddSubmitted(LeaveRequestSubmittedNotice notice) => Submitted.Add(notice);

        public void AddReviewed(LeaveRequestReviewedNotice notice) => throw new NotSupportedException();
    }

    [Fact]
    public async Task TheEmployeeNameIsTrimmed()
    {
        var publisher = new RecordingPublisher();
        var request = NewRequest();
        var notices = new LeaveRequestNotices(
            new FakeMembers(Guid.CreateVersion7()),
            new FakeHr(new HrEmployeeName(request.EmployeeId, "Ana", string.Empty)),
            publisher);

        await notices.SubmittedAsync(request, Guid.CreateVersion7(), Now, Ct);

        Assert.Equal("Ana", Assert.Single(publisher.Submitted).EmployeeName);
    }

    [Fact]
    public async Task AnEmployeeThatTheDirectoryDoesNotFindFailsTheUseCase()
    {
        var publisher = new RecordingPublisher();
        var notices = new LeaveRequestNotices(new FakeMembers(Guid.CreateVersion7()), new FakeHr(), publisher);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => notices.SubmittedAsync(NewRequest(), Guid.CreateVersion7(), Now, Ct));

        Assert.Empty(publisher.Submitted);
    }
}
