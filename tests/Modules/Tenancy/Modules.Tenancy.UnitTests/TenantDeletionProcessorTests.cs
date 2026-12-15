using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08 §2.3.3: primero cada módulo borra lo suyo y sólo entonces Tenancy suelta la empresa.</summary>
public sealed class TenantDeletionProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public List<string> Steps { get; } = [];
        public Tenant Target { get; } = Tenant.Create(TenantId.New(), "mi-empresa", "Mi Empresa", "es-CO",
            "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now.AddDays(-30));
        public Membership[] Members { get; }
        public Membership Outsider { get; }
        public StepsTenantRepository Tenants { get; }
        public InMemoryMembershipRepository Memberships { get; }
        public InMemoryTenantDeletions Deletions { get; } = new();
        public FixedTenantPendingData Pending { get; } = new();
        public RecordingOutboxWriter Outbox { get; } = new();
        public RecordingAuditRecorder Audit { get; } = new();
        public TenantDeletion Deletion { get; }

        public Fixture(bool tenantExists = true)
        {
            Members =
            [
                Membership.CreateActive(MembershipId.New(), Guid.CreateVersion7(), Target.Id, ["admin"], "test", Now.AddDays(-2)),
                Membership.CreateActive(MembershipId.New(), Guid.CreateVersion7(), Target.Id, ["advisor"], "test", Now.AddDays(-2)),
            ];
            Outsider = Membership.CreateActive(
                MembershipId.New(), Members[1].UserId, TenantId.New(), ["advisor"], "test", Now.AddDays(-2));
            Tenants = tenantExists ? new StepsTenantRepository(Steps, Target) : new StepsTenantRepository(Steps);
            // Como salen de la base: sin los eventos de su creación.
            foreach (var member in Members)
            {
                member.PullDomainEvents();
            }

            Memberships = new InMemoryMembershipRepository([.. Members, Outsider]);
            Deletion = Deletions.Seed(Target.Id);
        }

        public Task ProcessAsync(params ITenantDataPurger[] purgers) => ProcessAsync([], purgers);

        public Task ProcessAsync(ITenantProviderOffboarding[] offboardings, params ITenantDataPurger[] purgers) =>
            new TenantDeletionProcessor(
                    Pending,
                    purgers,
                    offboardings,
                    new StepsUnitOfWork(Steps),
                    new TenantDeletionCompletion(
                        Tenants, Memberships, Deletions, Outbox, Audit, new StepsUnitOfWork(Steps), new FixedClock(Now),
                        new RecordingTenantAccessVersion(Steps)))
                .ProcessAsync(Deletion, TestContext.Current.CancellationToken);

        public void AssertTheTenantWasKept()
        {
            Assert.Empty(Tenants.Removed);
            Assert.Equal(3, Memberships.All.Count);
            Assert.Empty(Outbox.Events);
            Assert.Empty(Audit.Entries);
            // El único save permitido es el del registro de la baja, que va antes de los purgadores.
            Assert.Equal(Deletion.ProviderOffboarding is null ? 0 : 1, Steps.Count(step => step == "save"));
            Assert.Equal(TenantDeletionStatus.Running, Deletion.Status);
        }
    }

    private sealed class RecordingPurger(
        List<string> steps, string source, int rows, Exception? failure = null, int stage = TenantDataPurgeStage.Default)
        : ITenantDataPurger
    {
        public string Source => source;

        public int Stage => stage;

        public IReadOnlyCollection<TenantDataTable> Tables => [];

        public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            steps.Add($"purge:{source}:{tenantId}");
            return failure is null ? Task.FromResult(rows) : Task.FromException<int>(failure);
        }
    }

    private sealed class RecordingOffboarding(
        List<string> steps, Exception? failure, params ProviderOffboardingResult[] results) : ITenantProviderOffboarding
    {
        public RecordingOffboarding(List<string> steps, params ProviderOffboardingResult[] results)
            : this(steps, null, results)
        {
        }

        public string Source => "integrations";

        public Task<IReadOnlyList<ProviderOffboardingResult>> OffboardAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            steps.Add($"offboard:{Source}:{tenantId}");
            return failure is null
                ? Task.FromResult<IReadOnlyList<ProviderOffboardingResult>>(results)
                : Task.FromException<IReadOnlyList<ProviderOffboardingResult>>(failure);
        }
    }

    // Spec 2026-12-10 §2.4, criterio 1: la baja corre antes de cualquier purgador, con las credenciales todavía en su sitio, y se
    // guarda antes de purgar.
    [Fact]
    public async Task TheProvidersAreOffboardedBeforeAnyPurgerRuns()
    {
        var fixture = new Fixture();
        var target = fixture.Target.Id.Value;

        await fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps, new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Done, null))],
            new RecordingPurger(fixture.Steps, "storage", 3),
            new RecordingPurger(fixture.Steps, "integrations", 2));

        Assert.Equal(
            [$"offboard:integrations:{target}", "save", $"purge:storage:{target}", $"purge:integrations:{target}", $"bump:{target}", "save", $"bump:{target}"],
            fixture.Steps.Where(step => step != "read-tenant"));
        Assert.Equal([new TenantDeletionProviderEntry("whatsapp-cloud", "222", "Done", null)], fixture.Deletion.ProviderOffboarding);
    }

    // Criterio 2: un proveedor que falla no frena la eliminación; el registro dice qué cuenta no se dio de baja.
    [Fact]
    public async Task AProviderFailureIsRecordedAndTheDeletionStillCompletes()
    {
        var fixture = new Fixture();

        await fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps, new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "http_500"))],
            new RecordingPurger(fixture.Steps, "storage", 1));

        Assert.Equal(TenantDeletionStatus.Completed, fixture.Deletion.Status);
        Assert.Equal(
            [new TenantDeletionProviderEntry("whatsapp-cloud", "222", "Failed", "http_500")],
            fixture.Deletion.ProviderOffboarding);
    }

    [Fact]
    public async Task ARetryDoesNotOffboardAgain()
    {
        var fixture = new Fixture();
        fixture.Deletion.RecordProviderOffboarding([new TenantDeletionProviderEntry("shopify", "tienda-a.myshopify.com", "Done", null)]);

        await fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps)],
            new RecordingPurger(fixture.Steps, "storage", 1));

        Assert.DoesNotContain(fixture.Steps, step => step.StartsWith("offboard:", StringComparison.Ordinal));
        Assert.Contains($"purge:storage:{fixture.Target.Id.Value}", fixture.Steps);
        Assert.Equal(TenantDeletionStatus.Completed, fixture.Deletion.Status);
    }

    [Fact]
    public async Task APurgerFailureAfterTheOffboardingKeepsTheRecord()
    {
        var fixture = new Fixture();
        var target = fixture.Target.Id.Value;

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps, new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Done, null))],
            new RecordingPurger(fixture.Steps, "storage", 0, new InvalidOperationException("R2 is down"))));

        Assert.Equal([$"offboard:integrations:{target}", "save", $"purge:storage:{target}"], fixture.Steps);
        Assert.Equal([new TenantDeletionProviderEntry("instagram", "9001", "Done", null)], fixture.Deletion.ProviderOffboarding);
        Assert.Equal(TenantDeletionStatus.Running, fixture.Deletion.Status);
    }

    [Fact]
    public async Task AnOffboardingThatThrowsSavesNothingAndPurgesNothing()
    {
        var fixture = new Fixture();
        var failure = new InvalidOperationException("integrations database is down");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps, failure)],
            new RecordingPurger(fixture.Steps, "storage", 1)));

        Assert.Same(failure, error);
        Assert.Equal([$"offboard:integrations:{fixture.Target.Id.Value}"], fixture.Steps);
        Assert.Null(fixture.Deletion.ProviderOffboarding);
        fixture.AssertTheTenantWasKept();
    }

    [Fact]
    public async Task APendingTableStopsTheDeletionBeforeTheOffboarding()
    {
        var fixture = new Fixture();
        fixture.Pending.TablesWithData.Add("customers.customers.tenant_id");

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.ProcessAsync(
            [new RecordingOffboarding(fixture.Steps)],
            new RecordingPurger(fixture.Steps, "storage", 1)));

        Assert.Equal("tenancy.tenant.deletion_unsupported_data", error.Code);
        Assert.Empty(fixture.Steps);
        Assert.Null(fixture.Deletion.ProviderOffboarding);
    }

    [Fact]
    public async Task EveryPurgerRunsAndThenTheTenantIsReleasedWithItsMemberships()
    {
        var fixture = new Fixture();
        var target = fixture.Target.Id.Value;

        await fixture.ProcessAsync(new RecordingPurger(fixture.Steps, "storage", 3), new RecordingPurger(fixture.Steps, "identity", 2));

        // El primer save es el registro de la baja, vacío porque nadie implementa el puerto.
        Assert.Equal(
            ["save", $"purge:storage:{target}", $"purge:identity:{target}", $"bump:{target}", "save", $"bump:{target}"],
            fixture.Steps.Where(step => step != "read-tenant"));
        Assert.Equal([fixture.Target], fixture.Tenants.Removed);
        Assert.Equal([fixture.Outsider], fixture.Memberships.All);
        Assert.Equal(
            fixture.Members.Select(member => member.UserId).Order(),
            fixture.Outbox.Events.Cast<MembershipRemovedDomainEvent>().Select(value => value.UserId).Order());
        Assert.Equal([fixture.Target.Id], fixture.Deletions.ChangeLogsRemoved);
        Assert.Equal((TenantDeletionStatus.Completed, (DateTimeOffset?)Now), (fixture.Deletion.Status, fixture.Deletion.CompletedAt));
        Assert.Equal(new Dictionary<string, int> { ["storage"] = 3, ["identity"] = 2 }, fixture.Deletion.PurgedRows);
        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal(
            (target, fixture.Deletion.RequestedBy, "tenancy.tenant.deleted", "tenant"),
            (audit.TenantId, audit.ActorId, audit.Action, audit.ResourceType));
        Assert.Equal(["slug:mi-empresa", "rows:storage=3", "rows:identity=2"], audit.ChangedFields);
    }

    [Fact]
    public async Task APurgerOfALaterStageRunsAfterTheEarlierOnesWhateverTheRegistrationOrder()
    {
        var fixture = new Fixture();

        await fixture.ProcessAsync(
            new RecordingPurger(fixture.Steps, "after", 1, stage: TenantDataPurgeStage.AfterReferrers),
            new RecordingPurger(fixture.Steps, "default", 1));

        var target = fixture.Target.Id.Value;
        Assert.Equal(
            [$"purge:default:{target}", $"purge:after:{target}"],
            fixture.Steps.Where(step => step.StartsWith("purge:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AFailingPurgerSurfacesAndTheTenantIsKept()
    {
        var fixture = new Fixture();
        var failure = new InvalidOperationException("R2 is down");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.ProcessAsync(new RecordingPurger(fixture.Steps, "storage", 0, failure)));

        Assert.Same(failure, error);
        fixture.AssertTheTenantWasKept();
    }

    [Fact]
    public async Task DataOfAModuleNotCoveredStopsBeforeTheFirstPurger()
    {
        var fixture = new Fixture();
        fixture.Pending.TablesWithData.Add("customers.customers.tenant_id");

        var error = await Assert.ThrowsAsync<TenantDomainException>(() =>
            fixture.ProcessAsync(new RecordingPurger(fixture.Steps, "storage", 3)));

        Assert.Equal("tenancy.tenant.deletion_unsupported_data", error.Code);
        Assert.Empty(fixture.Steps);
        fixture.AssertTheTenantWasKept();
    }

    [Fact]
    public async Task AMissingTenantOnlyCompletesTheDeletion()
    {
        var fixture = new Fixture(tenantExists: false);

        await fixture.ProcessAsync();

        Assert.Equal(TenantDeletionStatus.Completed, fixture.Deletion.Status);
        Assert.Contains("save", fixture.Steps);
        Assert.Empty(fixture.Outbox.Events);
        Assert.Empty(fixture.Audit.Entries);
    }
}
