using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08 §2.3, <c>POST …/deletion</c>: el orden de los rechazos y lo que deja el éxito.</summary>
public sealed class RequestTenantDeletionHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public List<string> Steps { get; } = [];
        public Tenant Target { get; } = Tenant.Create(TenantId.New(), "mi-empresa", "Mi Empresa", "es-CO",
            "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now.AddDays(-30));
        private InMemoryTenantDeletions? _deletions;

        // Perezoso: comparte la lista Steps de la fixture, que un inicializador de campo no puede leer.
        public InMemoryTenantDeletions Deletions => _deletions ??= new(Steps);
        public FixedTenantPendingData Pending { get; } = new();
        public RecordingAuditRecorder Audit { get; } = new();
        public FixedOperatorTenantReader Reader { get; }
        public OperatorContext Context { get; } = new(Operator, OperatorPermissions.TenantsDelete);

        public Fixture(bool suspended = true)
        {
            if (suspended)
            {
                Target.Suspend(ChangeReason.Cancellation, Now.AddDays(-1));
            }

            Reader = new FixedOperatorTenantReader { Deletions = Deletions };
            Reader.Snapshots[Target.Id] = OperatorSnapshots.Of(Target.Id, OperatorSnapshots.Signup(), TenantStatus.Suspended);
        }

        public RequestTenantDeletionHandler Handler(IExecutionContext? context = null) =>
            new(new StepsTenantRepository(Steps, Target), Deletions, Pending, new StepsUnitOfWork(Steps), Audit,
                context ?? Context, new FixedOperatorTenant(Operator.Value), Reader, new FixedClock(Now),
                new RequestTenantDeletionValidator(), new RecordingTenantAccessVersion(Steps));

        public Task<OperatorTenantDetailDto> SendAsync(
            string? slug = "mi-empresa", string? note = "Empresa de pruebas", long? version = null, TenantId? target = null,
            IExecutionContext? context = null) =>
            Handler(context).HandleAsync(
                new RequestTenantDeletionCommand(Operator, target ?? Target.Id, slug, note, version ?? Target.Version),
                TestContext.Current.CancellationToken);

        public void AssertNothingWasWritten()
        {
            Assert.Empty(Deletions.Added);
            Assert.Empty(Audit.Entries);
            Assert.DoesNotContain("save", Steps);
        }
    }

    [Fact]
    public async Task ANonOperatorIsForbiddenBeforeTouchingAnyRepository()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            fixture.SendAsync(context: new OperatorContext(Operator, OperatorPermissions.TenantsManage)));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(fixture.Steps);
        Assert.Equal(0, fixture.Deletions.Lookups);
    }

    [Fact]
    public async Task TheOperatorTenantCannotBeDeleted()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(target: Operator));

        Assert.Equal("tenancy.tenant.operator_cannot_be_deleted", error.Code);
        fixture.AssertNothingWasWritten();
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => fixture.SendAsync(target: TenantId.New()));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
        fixture.AssertNothingWasWritten();
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflict()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => fixture.SendAsync(version: 1));

        Assert.Equal("concurrency.conflict", error.Code);
        fixture.AssertNothingWasWritten();
    }

    [Fact]
    public async Task AnActiveTenantIsNotInactive()
    {
        var fixture = new Fixture(suspended: false);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.tenant.not_inactive", error.Code);
        fixture.AssertNothingWasWritten();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpenDeletionIsInProgress(bool failed)
    {
        var fixture = new Fixture();
        fixture.Deletions.Seed(fixture.Target.Id, failed);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
        fixture.AssertNothingWasWritten();
    }

    [Theory]
    [InlineData("otra", "confirmationSlug")] // la clave la escribe el handler
    [InlineData("", "ConfirmationSlug")]
    [InlineData(null, "ConfirmationSlug")]
    public async Task AWrongSlugIsAValidationErrorOnThatField(string? slug, string key)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(slug: slug));

        Assert.Equal(key, Assert.Single(error.Errors).PropertyName);
        fixture.AssertNothingWasWritten();
    }

    [Fact]
    public async Task TheSlugIsComparedTrimmedAndWithoutCase()
    {
        var fixture = new Fixture();

        await fixture.SendAsync(slug: " Mi-Empresa ");

        Assert.Single(fixture.Deletions.Added);
    }

    [Fact]
    public async Task ANoteOverThreeHundredIsAValidationErrorOnThatField()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(note: new string('x', 301)));

        Assert.Equal("Note", Assert.Single(error.Errors).PropertyName);
        fixture.AssertNothingWasWritten();
    }

    [Fact]
    public async Task DataOfAModuleNotCoveredYetBlocksTheDeletion()
    {
        var fixture = new Fixture();
        fixture.Pending.TablesWithData.Add("customers.customers");

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync());

        Assert.Equal("tenancy.tenant.deletion_unsupported_data", error.Code);
        fixture.AssertNothingWasWritten();
    }

    // Spec 2026-12-08, revisión G1: la solicitud toma el mismo candado que los cambios de la consola sobre la empresa, antes de leer
    // nada, y el guard de la eliminación abierta corre con él tomado; se guarda y se commitea al final.
    [Fact]
    public async Task TheRequestTakesTheTenantChangeLockBeforeReadingAnything()
    {
        var fixture = new Fixture();

        await fixture.SendAsync();

        Assert.Equal($"lock:{fixture.Target.Id}", fixture.Steps[0]);
        Assert.Equal(["save", "commit"], fixture.Steps.Where(step => step is "save" or "commit"));
        Assert.True(fixture.Deletions.StepsAtLookup[^1] > 0, "The deletion guard must run after the tenant change lock is taken.");
    }

    [Fact]
    public async Task TheRequestRecordsARunningDeletionAndAuditsIt()
    {
        var fixture = new Fixture();
        var version = fixture.Target.Version;

        var detail = await fixture.SendAsync();

        var deletion = Assert.Single(fixture.Deletions.Added);
        Assert.Equal(
            (TenantDeletionStatus.Running, fixture.Target.Id, "mi-empresa", "Mi Empresa", "Empresa de pruebas",
                fixture.Context.SubjectId, Now),
            (deletion.Status, deletion.TenantId, deletion.Slug, deletion.DisplayName, deletion.Note, deletion.RequestedBy,
                deletion.RequestedAt));
        Assert.Equal(version + 1, fixture.Target.Version);
        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal(
            (fixture.Target.Id.Value, "tenancy.tenant.deletion_requested", "tenant"),
            (audit.TenantId, audit.Action, audit.ResourceType));
        var target = fixture.Target.Id.Value;
        Assert.Equal(
            [$"bump:{target}", "save", $"bump:{target}"],
            fixture.Steps.Where(step => step == "save" || step.StartsWith("bump:", StringComparison.Ordinal)));
        Assert.Equal(("Running", Now), (detail.Deletion?.State, detail.Deletion?.RequestedAt));
    }
}
