using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-07, <c>POST …/modules/copy</c>.</summary>
public sealed class CopyTenantModulesHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public List<string> Steps { get; } = [];
        public TenantId Source { get; } = TenantId.New();
        public Tenant Target { get; } = Tenant.Create(TenantId.New(), "destino", "Destino", "es-CO",
            "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now.AddDays(-30));
        public StepsTenantModuleRepository Modules { get; }
        public RecordingTenantChangeRepository Changes { get; } = new();
        public RecordingAuditRecorder Audit { get; } = new();
        public RecordingModulesActivated Activation { get; }
        public FixedOperatorTenantReader Reader { get; } = new();
        public OperatorContext Context { get; } = new(Operator, OperatorPermissions.ModulesManage);

        /// <summary>El destino tiene <c>catalog</c> activo y <c>pos</c> apagado; el origen, <c>catalog</c>,
        /// <c>companies</c>, <c>pos</c> y <c>wms</c> activos.</summary>
        public Fixture()
        {
            Activation = new RecordingModulesActivated(Steps);
            var catalog = TenantModule.Create(Target.Id, TenantModuleKeys.Catalog, TenantModuleSources.Signup, Now.AddDays(-30), null);
            var pos = TenantModule.Create(Target.Id, TenantModuleKeys.Pos, TenantModuleSources.Signup, Now.AddDays(-30), null);
            pos.Deactivate(Now.AddDays(-1));
            Modules = new StepsTenantModuleRepository(Steps, catalog, pos);
            Reader.Snapshots[Target.Id] = OperatorSnapshots.Of(Target.Id, [Active(TenantModuleKeys.Catalog)]);
            SourceHas(TenantModuleKeys.Catalog, TenantModuleKeys.Companies, TenantModuleKeys.Pos, TenantModuleKeys.Wms);
        }

        public void SourceHas(params TenantModuleKey[] keys) =>
            Reader.Snapshots[Source] = OperatorSnapshots.Of(Source, keys.Select(Active));

        public CopyTenantModulesHandler Handler(IExecutionContext? context = null) =>
            new(new StepsTenantRepository(Steps, Target), Modules, Changes, new StepsUnitOfWork(Steps), Audit,
                context ?? Context, new FixedOperatorTenant(Operator.Value), new StepsOperatorTenantReader(Steps, Reader),
                new FixedClock(Now), new CopyTenantModulesValidator(), new RecordingTenantAccessVersion(Steps), [Activation]);

        public Task<OperatorTenantDetailDto> SendAsync(string? reason = "contract", string? note = null) =>
            SendAsync(new CopyTenantModulesCommand(Operator, Target.Id, Source.Value, reason, note));

        public Task<OperatorTenantDetailDto> SendAsync(CopyTenantModulesCommand command) =>
            Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        public void AssertNothingWritten()
        {
            Assert.Empty(Modules.Added);
            Assert.Empty(Changes.Added);
            Assert.Empty(Audit.Entries);
            Assert.Empty(Activation.Calls);
            Assert.DoesNotContain("save", Steps);
            Assert.DoesNotContain("commit", Steps);
            Assert.DoesNotContain(Steps, step => step.StartsWith("bump:", StringComparison.Ordinal));
        }

        private static TenantModuleState Active(TenantModuleKey key) =>
            new(key, TenantModuleStatus.Active, DateTimeOffset.UnixEpoch, TenantModuleSources.Signup);
    }

    [Fact]
    public async Task ANonOperatorIsForbiddenBeforeTakingTheLockOrLookingUpAnything()
    {
        var fixture = new Fixture();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            fixture.Handler(new OperatorContext(Operator, OperatorPermissions.TenantsRead)).HandleAsync(
                new CopyTenantModulesCommand(Operator, TenantId.New(), null, null, null), TestContext.Current.CancellationToken));
        Assert.Empty(fixture.Steps);
        Assert.Empty(fixture.Reader.Asked);
    }

    // El contrato pide errors.sourceTenantId, errors.reason y errors.note, en camelCase.
    [Theory]
    [InlineData("missing-source", "contract", null, "sourceTenantId")]
    [InlineData("same-as-target", "contract", null, "sourceTenantId")]
    [InlineData("ok", null, null, "reason")]
    [InlineData("ok", "refund", null, "reason")]
    [InlineData("ok", "contract", "long", "note")]
    public async Task AnInvalidShapeIsAValidationErrorOnTheContractField(
        string source, string? reason, string? note, string field)
    {
        var fixture = new Fixture();
        Guid? sourceId = source switch
        {
            "missing-source" => null,
            "same-as-target" => fixture.Target.Id.Value,
            _ => fixture.Source.Value,
        };

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(
            new CopyTenantModulesCommand(
                Operator, fixture.Target.Id, sourceId, reason, note is null ? null : new string('x', 301))));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
        Assert.Empty(fixture.Steps);
    }

    // Candado sólo del destino, antes de leer nada, el origen incluido.
    [Fact]
    public async Task OnlyTheTargetIsLockedAndTheLockComesBeforeAnyRead()
    {
        var fixture = new Fixture();

        await fixture.SendAsync();

        Assert.Equal(
            [$"lock:{fixture.Target.Id}", "read-tenant", $"read-snapshot:{fixture.Source}", "read-modules"],
            fixture.Steps.Take(4));
        Assert.Single(fixture.Steps, step => step.StartsWith("lock:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => fixture.SendAsync(
            new CopyTenantModulesCommand(Operator, TenantId.New(), fixture.Source.Value, "contract", null)));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task AMissingSourceIsItsOwnDomainError()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(
            new CopyTenantModulesCommand(Operator, fixture.Target.Id, Guid.CreateVersion7(), "contract", null)));

        Assert.Equal("tenancy.modules.copy_source_not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task ATargetThatAlreadyHasEverythingIsNoChangesAndWritesNothing()
    {
        var fixture = new Fixture();
        fixture.SourceHas(TenantModuleKeys.Catalog);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.modules.no_changes", error.Code);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData("nonpayment")]
    [InlineData("cancellation")]
    public async Task ADeactivationReasonIsNotAllowed(string reason)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(reason));

        Assert.Equal("tenancy.modules.reason_not_allowed", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task TheCopyWritesOperatorRowsOneHistoryBatchAndItsOwnAudit()
    {
        var fixture = new Fixture();

        await fixture.SendAsync("courtesy", "Igual que el piloto");

        Assert.Equal(
            [(TenantModuleKeys.Companies, TenantModuleSources.Operator), (TenantModuleKeys.Wms, TenantModuleSources.Operator)],
            fixture.Modules.Added.Select(row => (row.ModuleKey, row.Source)));
        var reactivated = fixture.Modules.Rows.Single(row => row.ModuleKey == TenantModuleKeys.Pos);
        Assert.Equal((TenantModuleStatus.Active, Now), (reactivated.Status, reactivated.StatusChangedAt));

        Assert.Equal(
            [TenantModuleKeys.Companies, TenantModuleKeys.Pos, TenantModuleKeys.Wms],
            fixture.Changes.Added.Select(change => change.ModuleKey));
        Assert.Single(fixture.Changes.Added.Select(change => change.BatchId).Distinct());
        Assert.All(fixture.Changes.Added, change => Assert.Equal(
            (fixture.Target.Id, TenantChangeKind.Module, "active", ChangeReason.Courtesy, "Igual que el piloto", fixture.Context.SubjectId),
            (change.TenantId, change.Kind, change.ToStatus, change.Reason, change.Note, change.ActorUserId)));

        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal((fixture.Target.Id.Value, "tenancy.tenant_modules.copied", "tenant", fixture.Target.Id.Value.ToString()),
            (audit.TenantId, audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal(
            ["companies:none->active", "pos:inactive->active", "wms:none->active", "reason:courtesy", $"source:{fixture.Source.Value}"],
            audit.ChangedFields);
    }

    // Spec 2026-11-13, D-5 y 2026-11-28: bump antes y después del commit (sólo del destino) y el gancho al final, sólo
    // con lo prendido.
    [Fact]
    public async Task TheTargetIsBumpedAroundTheCommitAndTheHookGetsOnlyWhatWasActivated()
    {
        var fixture = new Fixture();

        await fixture.SendAsync();

        var target = fixture.Target.Id.Value;
        Assert.Equal(
            [$"bump:{target}", "save", "commit", $"bump:{target}", "activated"],
            fixture.Steps.SkipWhile(step => !step.StartsWith("bump:", StringComparison.Ordinal)).Take(5));
        var call = Assert.Single(fixture.Activation.Calls);
        Assert.Equal(fixture.Target.Id, call.TenantId);
        Assert.Equal([TenantModuleKeys.Companies, TenantModuleKeys.Pos, TenantModuleKeys.Wms], call.Keys);
    }

    [Fact]
    public async Task TheAnswerIsTheDetailOfTheTarget()
    {
        var fixture = new Fixture();

        var detail = await fixture.SendAsync();

        Assert.Equal(fixture.Target.Id.Value, detail.TenantId);
        Assert.Equal($"read-snapshot:{fixture.Target.Id}", fixture.Steps[^1]);
    }
}
