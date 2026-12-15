using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Hr.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using static Modules.Hr.UnitTests.HrTestData;

namespace Modules.Hr.UnitTests;

public sealed class ActivityWriterTests
{
    private static readonly Guid Subject = Guid.Parse("01900000-0000-7000-8000-0000000000f1");

    [Fact]
    public async Task AnActorNameLongerThanItsColumnIsCutWhenTheEntryIsWritten()
    {
        // Un miembro sin nombre se nombra por su correo, que puede medir hasta 254; hr.employee_activity.actor_name es varchar(200).
        var email = new string('a', 225) + "@example.com";
        var log = new FakeLog();
        var writer = new ActivityWriter(new FakeExecutionContext(), new FakeMembers(email), log, new FakeClock(), null!, null!);

        await writer.AppendAsync(
            HrTestData.TenantId, Hire(), HrActivityAction.EmployeeCreated, HrActivityCategory.Personal, null, [],
            TestContext.Current.CancellationToken);

        Assert.Equal(email[..200], Assert.Single(log.Entries).ActorName);
    }

    private sealed class FakeLog : IEmployeeActivityLog
    {
        public List<EmployeeActivityEntry> Entries { get; } = [];

        public void Append(EmployeeActivityEntry entry) => Entries.Add(entry);

        public Task<(IReadOnlyList<EmployeeActivityEntry> Items, int Total)> ListAsync(
            Guid tenantId, EmployeeId id, IReadOnlySet<HrActivityCategory> categories, int page, int pageSize,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeExecutionContext : IExecutionContext
    {
        public Guid SubjectId => Subject;

        public TenantId TenantId => new(HrTestData.TenantId);

        public bool HasPermission(string permission) => true;
    }

    private sealed class FakeMembers(string name) : IHrMemberDirectory
    {
        public Task<IReadOnlyList<HrMemberRef>> FindAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HrMemberRef>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HrMemberRef>> ListWithPermissionAsync(
            Guid tenantId, string permission, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HrMemberRef?> FindBySubjectAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
            Task.FromResult<HrMemberRef?>(new HrMemberRef(Guid.NewGuid(), name, true, HrMemberStatus.Active));

        public Task<HrMemberRef?> FindByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }
}
