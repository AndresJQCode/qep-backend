using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-05: <c>POST …/modules/{moduleKey}/menu-visibility</c>. Esconder la entrada del menú no toca el
/// estado del módulo, así que no hay historial ni subida de versión de acceso.</summary>
public sealed class ChangeModuleMenuVisibilityHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public Fixture(bool withCatalogRow = true, bool alreadyHidden = false)
        {
            Target = Tenant.Create(TenantId.New(), "origen-botanico", "Origen Botánico", "es-CO",
                "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now.AddDays(-30));
            Rows = withCatalogRow
                ? [TenantModule.Create(Target.Id, TenantModuleKeys.Catalog, TenantModuleSources.Signup, Now.AddDays(-30), null)]
                : [];
            if (alreadyHidden)
            {
                Rows[0].ChangeMenuVisibility(hidden: true);
            }

            Modules = new StepsTenantModuleRepository(Steps, [.. Rows]);
            Reader.Snapshots[Target.Id] = OperatorSnapshots.Of(Target.Id, OperatorSnapshots.Signup());
        }

        public List<string> Steps { get; } = [];
        public Tenant Target { get; }
        public List<TenantModule> Rows { get; }
        public StepsTenantModuleRepository Modules { get; }
        public RecordingAuditRecorder Audit { get; } = new();
        public FixedOperatorTenantReader Reader { get; } = new();
        public OperatorContext Context { get; } = new(Operator, OperatorPermissions.ModulesManage);

        public ChangeModuleMenuVisibilityHandler Handler(IExecutionContext? context = null) =>
            new(new StepsTenantRepository(Steps, Target), Modules, new StepsUnitOfWork(Steps), Audit,
                context ?? Context, new FixedOperatorTenant(Operator.Value), Reader, new FixedClock(Now),
                new ChangeModuleMenuVisibilityValidator(), Deletions);

        public InMemoryTenantDeletions Deletions { get; } = new();

        public Task<OperatorTenantDetailDto> SendAsync(
            string moduleKey, bool? hidden, TenantId? target = null, IExecutionContext? context = null) =>
            Handler(context).HandleAsync(
                new ChangeModuleMenuVisibilityCommand(Operator, target ?? Target.Id, moduleKey, hidden),
                TestContext.Current.CancellationToken);

        public void AssertNothingWritten()
        {
            Assert.Empty(Audit.Entries);
            Assert.DoesNotContain("save", Steps);
            Assert.DoesNotContain("commit", Steps);
        }
    }

    // Spec 2026-12-08: con la empresa a medio borrar no se le cambia nada.
    [Fact]
    public async Task ATenantBeingDeletedCannotChangeItsMenu()
    {
        var fixture = new Fixture();
        fixture.Deletions.Seed(fixture.Target.Id);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync("catalog", true));

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
        Assert.False(fixture.Rows[0].HiddenInMenu);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("purchases")]
    [InlineData("not-a-module")]
    public async Task OnlyCatalogCanBeHiddenAndAnUnknownKeyIsNotA500(string moduleKey)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync(moduleKey, true));

        Assert.Equal("tenancy.modules.menu_hiding_not_supported", error.Code);
        Assert.Empty(fixture.Steps);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task HidingWithoutARowIsRefused()
    {
        var fixture = new Fixture(withCatalogRow: false);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync("catalog", true));

        Assert.Equal("tenancy.modules.menu_hiding_requires_active", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task HidingAnInactiveRowIsRefused()
    {
        var fixture = new Fixture();
        fixture.Rows[0].Deactivate(Now);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.SendAsync("catalog", true));

        Assert.Equal("tenancy.modules.menu_hiding_requires_active", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task ShowingWithoutARowIsOkAndWritesNothing()
    {
        var fixture = new Fixture(withCatalogRow: false);

        var detail = await fixture.SendAsync("catalog", false);

        Assert.Equal(fixture.Target.Id.Value, detail.TenantId);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameValueIsOkAndNeitherSavesNorAudits(bool alreadyHidden)
    {
        var fixture = new Fixture(alreadyHidden: alreadyHidden);

        await fixture.SendAsync("catalog", alreadyHidden);

        fixture.AssertNothingWritten();
        Assert.Equal(alreadyHidden, fixture.Rows[0].HiddenInMenu);
    }

    [Theory]
    [InlineData(false, true, "tenancy.module.menu_hidden", "hidden_in_menu:false->true")]
    [InlineData(true, false, "tenancy.module.menu_shown", "hidden_in_menu:true->false")]
    public async Task ChangingTheValueSavesAndAuditsInTheSameTransaction(
        bool alreadyHidden, bool hidden, string action, string field)
    {
        var fixture = new Fixture(alreadyHidden: alreadyHidden);

        await fixture.SendAsync("catalog", hidden);

        Assert.Equal(hidden, fixture.Rows[0].HiddenInMenu);
        var audit = Assert.Single(fixture.Audit.Entries);
        Assert.Equal(
            (fixture.Target.Id.Value, fixture.Context.SubjectId, action, "tenant", fixture.Target.Id.ToString()),
            (audit.TenantId, audit.ActorId, audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal(["module:catalog", field], audit.ChangedFields);
        Assert.Equal([$"lock:{fixture.Target.Id}", "read-tenant", "read-modules", "save", "commit"], fixture.Steps);
        Assert.Empty(fixture.Modules.Added);
    }

    [Fact]
    public async Task ARequestWithoutHiddenIsAValidationErrorOnTheLowercaseField()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync("catalog", null));

        Assert.Equal("hidden", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(fixture.Steps);
    }

    [Fact]
    public async Task ItRequiresModulesManageFromTheOperatorTenant()
    {
        var fixture = new Fixture();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.SendAsync(
            "catalog", true, context: new OperatorContext(Operator, OperatorPermissions.TenantsRead)));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.SendAsync(
            "catalog", true, context: new OperatorContext(TenantId.New(), OperatorPermissions.ModulesManage)));

        Assert.Empty(fixture.Steps);
        Assert.Empty(fixture.Reader.Asked);
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            fixture.SendAsync("catalog", true, target: TenantId.New()));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task TheResponseCarriesTheHiddenFlagOfTheDetail()
    {
        var fixture = new Fixture();
        fixture.Reader.Snapshots[fixture.Target.Id] = OperatorSnapshots.Of(
            fixture.Target.Id,
            OperatorSnapshots.Signup().Select(state =>
                state.Key == TenantModuleKeys.Catalog ? state with { HiddenInMenu = true } : state));

        var detail = await fixture.SendAsync("catalog", true);

        Assert.True(Assert.Single(detail.Modules, module => module.Key == "catalog").HiddenInMenu);
        Assert.All(detail.Modules.Where(module => module.Key != "catalog"), module => Assert.False(module.HiddenInMenu));
    }
}
