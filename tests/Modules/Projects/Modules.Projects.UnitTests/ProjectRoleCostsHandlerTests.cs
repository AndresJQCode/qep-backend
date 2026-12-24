using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Leer y guardar el costo por hora de los roles (spec 2026-12-23, tarjeta 672). El repositorio, el reloj de la empresa y la moneda son
/// dobles de borde; las cifras son literales.</summary>
public sealed class ProjectRoleCostsHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid Support = Guid.Parse("01900000-0000-7000-8000-000000000a03");
    // 28 de febrero a las 23:00 en Bogotá: en UTC ya es marzo.
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 4, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectRoleCostRepository _costs = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();

    public ProjectRoleCostsHandlerTests()
    {
        _roles.Stored.AddRange(ProjectRoleCatalog.Replace(
            Tenant,
            [],
            [
                new ProjectRoleInput(Developer, "Desarrollo", RoleRates.Of(("COP", 100_000m)), false),
                new ProjectRoleInput(Designer, "Diseño", RoleRates.Of(("COP", 90_000m)), true),
                new ProjectRoleInput(Support, "Soporte", RoleRates.Of(("COP", 80_000m)), false),
            ],
            "COP",
            Now));
    }

    private static FakeExecutionContext Context(params string[] permissions) =>
        new(Tenant, permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);

    private ListProjectRoleCostsHandler List(params string[] permissions) =>
        new(Context(permissions), new FakeTenantModules(), _roles, _costs, new FakeTenantDefaultCurrency("COP"), new FakeTenantClock(Now));

    private SetProjectRoleCostHandler Set(params string[] permissions) =>
        new(
            Context(permissions), new FakeTenantModules(), new FakeClock(Now), _roles, _costs, new FakeTenantDefaultCurrency("COP"),
            new FakeTenantClock(Now), _unitOfWork, _audit, new SetProjectRoleCostValidator());

    private void Seed(Guid roleId, string currency, DateOnly from, decimal hourlyCost) =>
        _costs.Stored.Add(ProjectRoleCost.Create(Tenant, roleId, currency, from, hourlyCost, Now));

    private Task<ProjectRoleCostDto> SaveAsync(Guid roleId, decimal? hourlyCost, DateOnly? from, string? currency = null) =>
        Set().HandleAsync(
            new SetProjectRoleCostCommand(Tenant, roleId, new SetProjectRoleCostRequest(hourlyCost, from, currency)), CancellationToken.None);

    private Task<IReadOnlyList<ProjectRoleCostDto>> ReadAsync() =>
        List().HandleAsync(new ListProjectRoleCostsQuery(Tenant), CancellationToken.None);

    private static RoleCostDto Row(string currency, decimal hourlyCost, int year, int month, int day) =>
        new(currency, hourlyCost, new DateOnly(year, month, day));

    [Fact]
    public async Task EveryRoleComesInOrderAndOneWithoutACostIsNull()
    {
        Seed(Developer, "COP", new DateOnly(2026, 1, 1), 60_000m);
        Seed(Designer, "COP", new DateOnly(2026, 1, 1), 0m);

        var rows = await ReadAsync();

        Assert.Equal([Developer, Designer, Support], rows.Select(row => row.RoleId));
        Assert.Equal([60_000m, 0m, null], rows.Select(row => row.HourlyCost));
        Assert.Equal(new DateOnly?[] { new(2026, 1, 1), new(2026, 1, 1), null }, rows.Select(row => row.EffectiveFrom));
        Assert.Empty(rows[2].Costs);
        Assert.Empty(rows[2].History);
    }

    [Fact]
    public async Task AFutureCostIsOnlyInTheHistory()
    {
        Seed(Developer, "COP", new DateOnly(2026, 1, 1), 60_000m);
        Seed(Developer, "COP", new DateOnly(2026, 3, 1), 70_000m);

        var row = (await ReadAsync())[0];

        Assert.Equal((60_000m, new DateOnly(2026, 1, 1)), (row.HourlyCost, row.EffectiveFrom));
        Assert.Equal([Row("COP", 60_000m, 2026, 1, 1)], row.Costs);
        Assert.Equal([Row("COP", 70_000m, 2026, 3, 1), Row("COP", 60_000m, 2026, 1, 1)], row.History);
    }

    [Fact]
    public async Task TheRowFollowsTheTenantCurrencyAndTheOthersGoInCosts()
    {
        Seed(Developer, "USD", new DateOnly(2026, 1, 1), 20m);
        Seed(Developer, "COP", new DateOnly(2026, 1, 1), 60_000m);
        Seed(Designer, "USD", new DateOnly(2026, 1, 1), 15m);

        var rows = await ReadAsync();

        Assert.Equal(60_000m, rows[0].HourlyCost);
        Assert.Equal([Row("COP", 60_000m, 2026, 1, 1), Row("USD", 20m, 2026, 1, 1)], rows[0].Costs);
        Assert.Equal([Row("COP", 60_000m, 2026, 1, 1), Row("USD", 20m, 2026, 1, 1)], rows[0].History);
        Assert.Null(rows[1].HourlyCost);
        Assert.Null(rows[1].EffectiveFrom);
        Assert.Equal([Row("USD", 15m, 2026, 1, 1)], rows[1].Costs);
    }

    [Theory]
    [InlineData(ProjectsPermissions.Read)]
    [InlineData(ProjectsPermissions.Manage)]
    public async Task WithoutBillingManageItIsDenied(string permission)
    {
        var read = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => List(permission).HandleAsync(new ListProjectRoleCostsQuery(Tenant), CancellationToken.None));
        var write = await Assert.ThrowsAsync<RequestForbiddenException>(() => Set(permission).HandleAsync(
            new SetProjectRoleCostCommand(Tenant, Developer, new SetProjectRoleCostRequest(1m, new DateOnly(2026, 1, 1), null)),
            CancellationToken.None));

        Assert.Equal(("authorization.denied", "authorization.denied"), (read.Code, write.Code));
        Assert.Empty(_costs.Stored);
    }

    [Fact]
    public async Task ANewDateAddsAndTheSameDateReplaces()
    {
        await SaveAsync(Developer, 60_000m, new DateOnly(2026, 1, 1));
        await SaveAsync(Developer, 70_000m, new DateOnly(2026, 2, 1));

        var row = await SaveAsync(Developer, 65_000m, new DateOnly(2026, 1, 1));

        Assert.Equal([Row("COP", 70_000m, 2026, 2, 1), Row("COP", 65_000m, 2026, 1, 1)], row.History);
        Assert.Equal((70_000m, new DateOnly(2026, 2, 1)), (row.HourlyCost, row.EffectiveFrom));
    }

    [Fact]
    public async Task WithoutCurrencyItIsTheTenantCurrencyAndWithCurrencyTheOthersStay()
    {
        await SaveAsync(Developer, 60_000m, new DateOnly(2026, 1, 1));

        var row = await SaveAsync(Developer, 20m, new DateOnly(2026, 1, 1), "USD");

        Assert.Equal([Row("COP", 60_000m, 2026, 1, 1), Row("USD", 20m, 2026, 1, 1)], row.History);
    }

    [Fact]
    public async Task AnArchivedRoleTakesACost()
    {
        var row = await SaveAsync(Designer, 0m, new DateOnly(2026, 1, 1));

        Assert.Equal((Designer, 0m), (row.RoleId, row.HourlyCost));
    }

    [Fact]
    public async Task ARoleOfAnotherTenantIsNotFound()
    {
        var foreign = Guid.CreateVersion7();
        _roles.Stored.AddRange(ProjectRoleCatalog.Replace(
            Guid.CreateVersion7(), [], [new ProjectRoleInput(foreign, "Ajeno", RoleRates.Of(("COP", 100_000m)), false)], "COP", Now));

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SaveAsync(foreign, 1m, new DateOnly(2026, 1, 1)));

        Assert.Equal("projects.role.not_found", error.Code);
        Assert.Empty(_costs.Stored);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task TheAuditNamesTheFieldsAndNeverTheFigure()
    {
        await SaveAsync(Developer, 60_000m, new DateOnly(2026, 1, 1));
        await SaveAsync(Developer, 65_000m, new DateOnly(2026, 1, 1));

        var expected = (Tenant, "projects.role_cost.set", "role", Developer.ToString(), "success");
        Assert.Equal([expected, expected], _audit.Entries);
        Assert.Equal(2, _audit.ChangedFields.Count);
        Assert.Equal(["currency", "effectiveFrom", "hourlyCost"], _audit.ChangedFields[0]);
        Assert.Equal(["hourlyCost"], _audit.ChangedFields[1]);
        Assert.Equal(2, _unitOfWork.Saves);
    }

    [Fact]
    public async Task TheSameCostSavesAndAuditsNothing()
    {
        await SaveAsync(Developer, 60_000m, new DateOnly(2026, 1, 1));

        var row = await SaveAsync(Developer, 60_000m, new DateOnly(2026, 1, 1));

        Assert.Equal(60_000m, row.HourlyCost);
        Assert.Single(_audit.Entries);
        Assert.Equal(1, _unitOfWork.Saves);
    }
}

/// <summary>Lo que el formulario del costo puede mandar mal, con la clave del 422.</summary>
public sealed class SetProjectRoleCostValidatorTests
{
    private static readonly DateOnly From = new(2026, 1, 1);

    private static string[] KeysOf(decimal? hourlyCost, DateOnly? from, string? currency = null) =>
        [.. new SetProjectRoleCostValidator().Validate(new SetProjectRoleCostRequest(hourlyCost, from, currency))
            .Errors.Select(error => error.PropertyName)];

    [Theory]
    [InlineData(null)]
    [InlineData("-1")]
    [InlineData("1.234")]
    [InlineData("1000000000000")]
    public void AnInvalidCostMarksHourlyCost(string? figure) =>
        Assert.Equal(
            ["HourlyCost"],
            KeysOf(figure is null ? null : decimal.Parse(figure, System.Globalization.CultureInfo.InvariantCulture), From));

    [Fact]
    public void AMissingDateMarksEffectiveFrom() => Assert.Equal(["EffectiveFrom"], KeysOf(1m, null));

    [Theory]
    [InlineData("XXX")]
    [InlineData("")]
    public void AnUnknownCurrencyMarksCurrency(string currency) => Assert.Equal(["Currency"], KeysOf(1m, From, currency));

    [Theory]
    [InlineData(null)]
    [InlineData("USD")]
    public void AValidBodyPasses(string? currency)
    {
        Assert.Empty(KeysOf(0m, From, currency));
        Assert.Empty(KeysOf(999_999_999_999.99m, From, currency));
    }
}
