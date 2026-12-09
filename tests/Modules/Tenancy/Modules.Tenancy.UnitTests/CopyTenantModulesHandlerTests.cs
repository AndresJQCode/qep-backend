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

        /// <summary>El destino tiene <c>catalog</c> y <c>messaging</c> activos y <c>pos</c> apagado; el origen, <c>catalog</c>,
        /// <c>companies</c>, <c>pos</c> y <c>wms</c> activos: se prenden tres y se apaga <c>messaging</c>.</summary>
        public Fixture()
        {
            Activation = new RecordingModulesActivated(Steps);
            var catalog = TenantModule.Create(Target.Id, TenantModuleKeys.Catalog, TenantModuleSources.Signup, Now.AddDays(-30), null);
            var pos = TenantModule.Create(Target.Id, TenantModuleKeys.Pos, TenantModuleSources.Signup, Now.AddDays(-30), null);
            pos.Deactivate(Now.AddDays(-1));
            var messaging = TenantModule.Create(Target.Id, TenantModuleKeys.Messaging, TenantModuleSources.Signup, Now.AddDays(-30), null);
            Modules = new StepsTenantModuleRepository(Steps, catalog, pos, messaging);
            Reader.Snapshots[Target.Id] = OperatorSnapshots.Of(Target.Id, [Active(TenantModuleKeys.Catalog)]);
            SourceHas(TenantModuleKeys.Catalog, TenantModuleKeys.Companies, TenantModuleKeys.Pos, TenantModuleKeys.Wms);
        }

        public void SourceHas(params TenantModuleKey[] keys) =>
            Reader.Snapshots[Source] = OperatorSnapshots.Of(Source, keys.Select(Active));

        public CopyTenantModulesHandler Handler(IExecutionContext? context = null) =>
            new(new StepsTenantRepository(Steps, Target), Modules, Changes, new StepsUnitOfWork(Steps), Audit,
                context ?? Context, new FixedOperatorTenant(Operator.Value), new StepsOperatorTenantReader(Steps, Reader),
                new FixedClock(Now), new CopyTenantModulesValidator(), new RecordingTenantAccessVersion(Steps), [Activation],
                Deletions);

        private InMemoryTenantDeletions? _deletions;

        // Perezoso: comparte la lista Steps de la fixture, que un inicializador de campo no puede leer.
        public InMemoryTenantDeletions Deletions => _deletions ??= new(Steps);

        public Task<OperatorTenantDetailDto> SendAsync(
            string? activationReason = "contract", string? deactivationReason = "cancellation", string? note = null) =>
            SendAsync(new CopyTenantModulesCommand(
                Operator, Target.Id, Source.Value, activationReason, deactivationReason, note));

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
                new CopyTenantModulesCommand(Operator, TenantId.New(), null, null, null, null), TestContext.Current.CancellationToken));
        Assert.Empty(fixture.Steps);
        Assert.Empty(fixture.Reader.Asked);
    }

    // Spec 2026-12-08, revisión G1: la comprobación decisiva va con el candado ya tomado; antes del candado, una eliminación
    // pedida entre el guard y el candado dejaría pasar el cambio.
    [Fact]
    public async Task TheDeletionGuardRunsInsideTheLockWhenCopyingModules()
    {
        var fixture = new Fixture();

        await fixture.SendAsync();

        Assert.StartsWith("lock:", fixture.Steps[0]);
        Assert.NotEmpty(fixture.Deletions.StepsAtLookup);
        Assert.True(fixture.Deletions.StepsAtLookup[^1] > 0, "The deletion guard must run after the tenant change lock is taken.");
    }

    // Spec 2026-12-08: el destino a medio borrar no recibe la copia.
    [Fact]
    public async Task ATargetBeingDeletedCannotReceiveACopy()
    {
        var fixture = new Fixture();
        fixture.Deletions.Seed(fixture.Target.Id);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
        fixture.AssertNothingWritten();
    }

    // El contrato pide errors.sourceTenantId, errors.activationReason, errors.deactivationReason y errors.note.
    [Theory]
    [InlineData("missing-source", "contract", "cancellation", null, "sourceTenantId")]
    [InlineData("same-as-target", "contract", "cancellation", null, "sourceTenantId")]
    [InlineData("ok", "refund", "cancellation", null, "activationReason")]
    [InlineData("ok", "contract", "", null, "deactivationReason")]
    [InlineData("ok", "contract", "cancellation", "long", "note")]
    public async Task AnInvalidShapeIsAValidationErrorOnTheContractField(
        string source, string? activationReason, string? deactivationReason, string? note, string field)
    {
        var fixture = new Fixture();
        Guid? sourceId = source switch
        {
            "missing-source" => null,
            "same-as-target" => fixture.Target.Id.Value,
            _ => fixture.Source.Value,
        };

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(new CopyTenantModulesCommand(
            Operator, fixture.Target.Id, sourceId, activationReason, deactivationReason,
            note is null ? null : new string('x', 301))));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
        Assert.Empty(fixture.Steps);
    }

    // Cada motivo es obligatorio sólo si hay cambios en su dirección, y eso se sabe después de leer los dos tenants.
    [Theory]
    [InlineData(null, "cancellation", "activationReason")]
    [InlineData("contract", null, "deactivationReason")]
    [InlineData(null, null, "activationReason,deactivationReason")]
    public async Task AMissingReasonForADirectionWithChangesIsAValidationErrorAndWritesNothing(
        string? activationReason, string? deactivationReason, string fields)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            fixture.SendAsync(activationReason, deactivationReason));

        Assert.Equal(fields.Split(','), error.Errors.Select(failure => failure.PropertyName));
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task AReasonOfADirectionWithoutChangesIsNotRequiredAndIsIgnored()
    {
        var onlyActivates = new Fixture();
        onlyActivates.SourceHas(TenantModuleKeys.Catalog, TenantModuleKeys.Messaging, TenantModuleKeys.Companies);
        await onlyActivates.SendAsync("contract", null);

        var ignored = new Fixture();
        ignored.SourceHas(TenantModuleKeys.Catalog, TenantModuleKeys.Messaging, TenantModuleKeys.Companies);
        await ignored.SendAsync("contract", "contract");

        var onlyDeactivates = new Fixture();
        onlyDeactivates.SourceHas(TenantModuleKeys.Catalog);
        await onlyDeactivates.SendAsync(null, "nonpayment");

        Assert.Equal(["companies:none->active", "activationReason:contract", $"source:{onlyActivates.Source.Value}"],
            Assert.Single(onlyActivates.Audit.Entries).ChangedFields);
        Assert.Equal(["companies:none->active", "activationReason:contract", $"source:{ignored.Source.Value}"],
            Assert.Single(ignored.Audit.Entries).ChangedFields);
        Assert.Equal(["messaging:active->inactive", "deactivationReason:nonpayment", $"source:{onlyDeactivates.Source.Value}"],
            Assert.Single(onlyDeactivates.Audit.Entries).ChangedFields);
        Assert.Empty(onlyDeactivates.Activation.Calls);
    }

    // Un origen sin módulos efectivos apaga todo en el destino: es válido.
    [Fact]
    public async Task ASourceWithoutModulesTurnsEverythingOff()
    {
        var fixture = new Fixture();
        fixture.SourceHas();

        await fixture.SendAsync(null, "cancellation");

        Assert.All(fixture.Modules.Rows, row => Assert.Equal(TenantModuleStatus.Inactive, row.Status));
        Assert.Equal(
            [TenantModuleKeys.Catalog, TenantModuleKeys.Messaging],
            fixture.Changes.Added.Select(change => change.ModuleKey));
        Assert.Empty(fixture.Activation.Calls);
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
            new CopyTenantModulesCommand(Operator, TenantId.New(), fixture.Source.Value, "contract", null, null)));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task AMissingSourceIsItsOwnDomainError()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(
            new CopyTenantModulesCommand(Operator, fixture.Target.Id, Guid.CreateVersion7(), "contract", null, null)));

        Assert.Equal("tenancy.modules.copy_source_not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task ATargetThatIsAlreadyEqualIsNoChangesAndWritesNothing()
    {
        var fixture = new Fixture();
        fixture.SourceHas(TenantModuleKeys.Catalog, TenantModuleKeys.Messaging);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.modules.no_changes", error.Code);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData("nonpayment", "cancellation")]
    [InlineData("contract", "courtesy")]
    public async Task AReasonOfTheOtherDirectionIsNotAllowed(string activationReason, string deactivationReason)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() =>
            fixture.SendAsync(activationReason, deactivationReason));

        Assert.Equal("tenancy.modules.reason_not_allowed", error.Code);
        fixture.AssertNothingWritten();
        Assert.All(
            fixture.Modules.Rows.Where(row => row.ModuleKey != TenantModuleKeys.Pos),
            row => Assert.Equal(TenantModuleStatus.Active, row.Status));
    }

    [Fact]
    public async Task TheCopyTurnsOnAndOffInOneHistoryBatchWithTheReasonOfEachDirectionAndItsOwnAudit()
    {
        var fixture = new Fixture();

        await fixture.SendAsync("courtesy", "nonpayment", "Igual que el piloto");

        Assert.Equal(
            [(TenantModuleKeys.Companies, TenantModuleSources.Operator), (TenantModuleKeys.Wms, TenantModuleSources.Operator)],
            fixture.Modules.Added.Select(row => (row.ModuleKey, row.Source)));
        var reactivated = fixture.Modules.Rows.Single(row => row.ModuleKey == TenantModuleKeys.Pos);
        Assert.Equal((TenantModuleStatus.Active, Now), (reactivated.Status, reactivated.StatusChangedAt));
        var turnedOff = fixture.Modules.Rows.Single(row => row.ModuleKey == TenantModuleKeys.Messaging);
        Assert.Equal((TenantModuleStatus.Inactive, Now), (turnedOff.Status, turnedOff.StatusChangedAt));

        Assert.Equal(
            [
                (TenantModuleKeys.Companies, "active", ChangeReason.Courtesy),
                (TenantModuleKeys.Pos, "active", ChangeReason.Courtesy),
                (TenantModuleKeys.Messaging, "inactive", ChangeReason.Nonpayment),
                (TenantModuleKeys.Wms, "active", ChangeReason.Courtesy),
            ],
            fixture.Changes.Added.Select(change => (change.ModuleKey!, change.ToStatus, change.Reason)));
        Assert.Single(fixture.Changes.Added.Select(change => change.BatchId).Distinct());
        Assert.All(fixture.Changes.Added, change => Assert.Equal(
            (fixture.Target.Id, TenantChangeKind.Module, "Igual que el piloto", fixture.Context.SubjectId),
            (change.TenantId, change.Kind, change.Note, change.ActorUserId)));

        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal((fixture.Target.Id.Value, "tenancy.tenant_modules.copied", "tenant", fixture.Target.Id.Value.ToString()),
            (audit.TenantId, audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal(
            [
                "companies:none->active", "pos:inactive->active", "messaging:active->inactive", "wms:none->active",
                "activationReason:courtesy", "deactivationReason:nonpayment", $"source:{fixture.Source.Value}",
            ],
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
