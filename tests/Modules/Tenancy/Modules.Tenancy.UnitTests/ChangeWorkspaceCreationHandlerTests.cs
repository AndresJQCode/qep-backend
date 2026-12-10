using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-02 § 4.3: <c>POST …/workspace-creation/changes</c>, con el mismo molde que los proveedores.</summary>
public sealed class ChangeWorkspaceCreationHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly TenantId Target = TenantId.New();
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public Fixture(bool allowed = false)
        {
            Creation = new FakeWorkspaceCreation(Steps);
            Creation.States[Target] = new WorkspaceCreationState(TenantStatus.Active, allowed);
            Reader.Snapshots[Target] = OperatorSnapshots.Of(Target, OperatorSnapshots.Signup());
        }

        public List<string> Steps { get; } = [];
        public FakeWorkspaceCreation Creation { get; }
        public RecordingTenantChangeRepository Changes { get; } = new();
        public RecordingAuditRecorder Audit { get; } = new();
        public FixedOperatorTenantReader Reader { get; } = new();
        public OperatorContext Context { get; } = new(Operator, OperatorPermissions.ModulesManage);

        public ChangeWorkspaceCreationHandler Handler(IExecutionContext? context = null) =>
            new(Creation, Changes, new StepsUnitOfWork(Steps), Audit, context ?? Context,
                new FixedOperatorTenant(Operator.Value), Reader, new FixedClock(Now), new ChangeWorkspaceCreationValidator(),
                Deletions);

        private InMemoryTenantDeletions? _deletions;

        // Perezoso: comparte la lista Steps de la fixture, que un inicializador de campo no puede leer.
        public InMemoryTenantDeletions Deletions => _deletions ??= new(Steps);

        public Task<OperatorTenantDetailDto> SendAsync(
            string? status, string? reason, string? note = null, TenantId? target = null, IExecutionContext? context = null) =>
            Handler(context).HandleAsync(
                new ChangeWorkspaceCreationCommand(Operator, target ?? Target, status, reason, note),
                TestContext.Current.CancellationToken);

        public void AssertNothingWritten()
        {
            Assert.Empty(Creation.Written);
            Assert.Empty(Changes.Added);
            Assert.Empty(Audit.Entries);
            Assert.DoesNotContain("commit", Steps);
        }
    }

    // Spec 2026-12-08, revisión G1: la comprobación decisiva va con el candado ya tomado; antes del candado, una eliminación
    // pedida entre el guard y el candado dejaría pasar el cambio.
    [Fact]
    public async Task TheDeletionGuardRunsInsideTheLockWhenChangingWorkspaceCreation()
    {
        var fixture = new Fixture();

        await fixture.SendAsync("active", "contract");

        Assert.StartsWith("lock:", fixture.Steps[0]);
        Assert.NotEmpty(fixture.Deletions.StepsAtLookup);
        Assert.True(fixture.Deletions.StepsAtLookup[^1] > 0, "The deletion guard must run after the tenant change lock is taken.");
    }

    // Spec 2026-12-08: con la empresa a medio borrar no se le cambia nada.
    [Fact]
    public async Task ATenantBeingDeletedCannotChangeItsWorkspaceCreation()
    {
        var fixture = new Fixture();
        fixture.Deletions.Seed(Target);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync("active", "contract"));

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData(false, "active", "contract", "inactive", "tenancy.workspace_creation.enabled")]
    [InlineData(true, "inactive", "nonpayment", "active", "tenancy.workspace_creation.disabled")]
    public async Task ChangingTheSwitchWritesTheColumnTheHistoryAndTheAudit(
        bool allowed, string status, string reason, string from, string action)
    {
        var fixture = new Fixture(allowed);

        await fixture.SendAsync(status, reason, " Contrato firmado ");

        Assert.Equal([(Target, !allowed)], fixture.Creation.Written);
        var change = Assert.Single(fixture.Changes.Added);
        Assert.Equal(
            (Target, TenantChangeKind.WorkspaceCreation, from, status, (TenantModuleKey?)null, (string?)null),
            (change.TenantId, change.Kind, change.FromStatus, change.ToStatus, change.ModuleKey, change.ProviderKey));
        Assert.Equal(
            (reason, "Contrato firmado", fixture.Context.SubjectId, Now),
            (TenantChangeVocabulary.ToText(change.Reason), change.Note, change.ActorUserId, change.OccurredAt));
        Assert.NotEqual(Guid.Empty, change.BatchId);
        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal(
            (Target.Value, fixture.Context.SubjectId, action, "tenant", Target.ToString()),
            (audit.TenantId, audit.ActorId, audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal([$"workspace_creation:{from}->{status}", $"reason:{reason}"], audit.ChangedFields);
        // El candado antes de leer; la columna, el historial y la auditoría en la misma transacción.
        Assert.Equal([$"lock:{Target}", "read-switch", "write-switch", "save", "commit"], fixture.Steps);
    }

    [Theory]
    [InlineData(true, "active", "contract")]
    [InlineData(false, "inactive", "cancellation")]
    public async Task LeavingItAsItIsIsNoChange(bool allowed, string status, string reason)
    {
        var fixture = new Fixture(allowed);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(status, reason));

        Assert.Equal("tenancy.workspace_creation.no_changes", error.Code);
        fixture.AssertNothingWritten();
    }

    // El motivo antes que el «sin cambios», como los proveedores.
    [Theory]
    [InlineData(false, "active", "nonpayment")]
    [InlineData(false, "active", "cancellation")]
    [InlineData(true, "active", "nonpayment")]
    [InlineData(true, "inactive", "contract")]
    [InlineData(true, "inactive", "courtesy")]
    public async Task AReasonOfTheOtherDirectionIsRefused(bool allowed, string status, string reason)
    {
        var fixture = new Fixture(allowed);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(status, reason));

        Assert.Equal("tenancy.workspace_creation.reason_not_allowed", error.Code);
        fixture.AssertNothingWritten();
    }

    public static TheoryData<string?, string?, string?, string> InvalidShapes() => new()
    {
        { null, "contract", null, "Status" },
        { "on", "contract", null, "Status" },
        { "active", null, null, "Reason" },
        { "active", "refund", null, "Reason" },
        { "active", "contract", new string('x', 301), "Note" },
    };

    [Theory]
    [MemberData(nameof(InvalidShapes))]
    public async Task AnInvalidShapeIsAValidationErrorWithItsField(string? status, string? reason, string? note, string field)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(status, reason, note));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
        Assert.Empty(fixture.Steps);
    }

    // Doble capa: un no autorizado nunca toma el candado ni busca el destino.
    [Fact]
    public async Task ItRequiresModulesManageFromTheOperatorTenant()
    {
        var fixture = new Fixture();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.SendAsync(
            "active", "contract", context: new OperatorContext(Operator, OperatorPermissions.TenantsRead)));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.SendAsync(
            "active", "contract", context: new OperatorContext(TenantId.New(), OperatorPermissions.ModulesManage)));

        Assert.Empty(fixture.Steps);
        Assert.Empty(fixture.Reader.Asked);
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            fixture.SendAsync("active", "contract", target: TenantId.New()));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task TheResponseIsTheDetailReadAfterTheCommit()
    {
        var fixture = new Fixture();
        fixture.Reader.Snapshots[Target] = OperatorSnapshots.Of(Target, OperatorSnapshots.Signup()) with
        {
            AllowMemberWorkspaceCreation = true,
            LastWorkspaceCreationChange = new TenantStatusChange(Now, ChangeReason.Contract),
        };

        var detail = await fixture.SendAsync("active", "contract");

        Assert.Equal(new OperatorWorkspaceCreationDto("active", Now, "contract"), detail.WorkspaceCreation);
    }

    [Fact]
    public async Task ATenantTheConsoleNeverTouchedHasNeitherDateNorReason()
    {
        var fixture = new Fixture();

        var detail = await fixture.SendAsync("active", "contract");

        Assert.Equal(new OperatorWorkspaceCreationDto("inactive", null, null), detail.WorkspaceCreation);
    }
}
