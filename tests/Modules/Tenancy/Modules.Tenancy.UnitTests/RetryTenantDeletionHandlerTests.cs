using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08 §2.3, <c>POST …/deletion/retry</c>, y la decisión D3 para lo que no está en <c>Failed</c>.</summary>
public sealed class RetryTenantDeletionHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly TenantId Target = TenantId.New();
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public Fixture()
        {
            Reader = new FixedOperatorTenantReader { Deletions = Deletions };
            Reader.Snapshots[Target] = OperatorSnapshots.Of(Target, OperatorSnapshots.Signup(), TenantStatus.Suspended);
        }

        public List<string> Steps { get; } = [];
        public InMemoryTenantDeletions Deletions { get; } = new();
        public RecordingAuditRecorder Audit { get; } = new();
        public FixedOperatorTenantReader Reader { get; }
        public OperatorContext Context { get; } = new(Operator, OperatorPermissions.TenantsDelete);

        public Task<OperatorTenantDetailDto> SendAsync(TenantId? target = null, IExecutionContext? context = null) =>
            new RetryTenantDeletionHandler(
                    Deletions, new StepsUnitOfWork(Steps), Audit, context ?? Context, new FixedOperatorTenant(Operator.Value),
                    Reader, new FixedClock(Now))
                .HandleAsync(new RetryTenantDeletionCommand(Operator, target ?? Target), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AFailedDeletionRunsAgainAndIsAudited()
    {
        var fixture = new Fixture();
        var deletion = fixture.Deletions.Seed(Target, failed: true);

        var detail = await fixture.SendAsync();

        Assert.Equal(TenantDeletionStatus.Running, deletion.Status);
        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal(
            (Target.Value, fixture.Context.SubjectId, "tenancy.tenant.deletion_retried", "tenant"),
            (audit.TenantId, audit.ActorId, audit.Action, audit.ResourceType));
        Assert.Equal(["save"], fixture.Steps);
        Assert.Equal("Running", detail.Deletion?.State);
    }

    // D3: un doble clic no cambia nada.
    [Fact]
    public async Task ARunningDeletionIsAnsweredWithoutChanges()
    {
        var fixture = new Fixture();
        fixture.Deletions.Seed(Target);

        var detail = await fixture.SendAsync();

        Assert.Equal("Running", detail.Deletion?.State);
        Assert.Empty(fixture.Audit.Entries);
        Assert.Empty(fixture.Steps);
    }

    // D3: sin eliminación abierta lo real es que ya terminó y la empresa no existe.
    [Fact]
    public async Task WithoutAnOpenDeletionItIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => new Fixture().SendAsync());

        Assert.Equal("tenancy.tenant.not_found", error.Code);
    }

    [Fact]
    public async Task WithoutTheDeletePermissionItIsForbidden()
    {
        var fixture = new Fixture();
        var deletion = fixture.Deletions.Seed(Target, failed: true);

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            fixture.SendAsync(context: new OperatorContext(Operator, OperatorPermissions.TenantsManage)));

        Assert.Equal(TenantDeletionStatus.Failed, deletion.Status);
        Assert.Equal(0, fixture.Deletions.Lookups);
    }
}
