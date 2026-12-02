using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.2 (R2): <c>GET /settings</c> con modos y umbrales y <c>PUT /settings/assignment</c>, con dobles en memoria.</summary>
public sealed class AssignmentSettingsHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Store
    {
        public WmsSettings? Row { get; set; }

        public List<TaskAssignmentModeSetting> Modes { get; } = [];
    }

    private sealed class FakeSettings(Store store) : IWmsSettingsRepository
    {
        public Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(store.Row);

        public Task<WmsSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(store.Row);

        public void Add(WmsSettings settings) => store.Row = settings;
    }

    private sealed class FakeModes(Store store) : ITaskAssignmentModeRepository
    {
        public Task<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>>(store.Modes.ToDictionary(row => row.TaskType, row => row.Mode));

        public Task<IReadOnlyList<TaskAssignmentModeSetting>> ListForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskAssignmentModeSetting>>([.. store.Modes]);

        public void Add(TaskAssignmentModeSetting setting) => store.Modes.Add(setting);
    }

    private static (TaskWorld World, Store Store) Arrange() => (new TaskWorld(), new Store());

    private static UpdateAssignmentSettingsHandler Update(TaskWorld world, Store store) =>
        new(world.Context(), world.Authorization, new FakeSettings(store), new FakeModes(store), world.UnitOfWork(), world.Recorder(), world.Clock(),
            new UpdateAssignmentSettingsValidator());

    private static GetWmsSettingsHandler Get(TaskWorld world, Store store) =>
        new(world.Context(), world.Authorization, new FakeSettings(store), new FakeModes(store));

    private static UpdateAssignmentSettingsCommand Command(long version, int? signal = null, int? inactivity = null, params (string? Type, string? Mode)[] modes) =>
        new(TaskWorld.Tenant, [.. modes.Select(mode => new AssignmentModeRequest(mode.Type, mode.Mode))], signal, inactivity, version);

    [Fact]
    public async Task WithoutARowEveryTypeIsFreeWithTheDefaultThresholds()
    {
        var (world, store) = Arrange();

        var dto = await Get(world, store).HandleAsync(new GetWmsSettingsQuery(TaskWorld.Tenant), Ct);

        Assert.Equal(
            [("Move", "Free"), ("Count", "Free"), ("Putaway", "Free"), ("Replenish", "Free"), ("Pick", "Free"), ("Pack", "Free"), ("Stage", "Free"), ("Exchange", "Free"), ("CrossDock", "Free")],
            dto.AssignmentModes.Select(mode => (mode.Type, mode.Mode)));
        Assert.Equal((10, 30, 0L), ((int)dto.SignalLostMinutes, (int)dto.InactivityMinutes, dto.Version));
    }

    [Fact]
    public async Task VersionZeroCreatesTheRowWithTheModesAndAudits()
    {
        var (world, store) = Arrange();

        var dto = await Update(world, store).HandleAsync(Command(0, 15, null, ("Putaway", "Automatic"), ("Count", "Manual")), Ct);

        Assert.Equal(1, dto.Version);
        Assert.Equal(
            [("Move", "Free"), ("Count", "Manual"), ("Putaway", "Automatic"), ("Replenish", "Free"), ("Pick", "Free"), ("Pack", "Free"), ("Stage", "Free"), ("Exchange", "Free"), ("CrossDock", "Free")],
            dto.AssignmentModes.Select(mode => (mode.Type, mode.Mode)));
        Assert.Equal((15, 30), ((int)dto.SignalLostMinutes, (int)dto.InactivityMinutes));
        var (action, fields) = Assert.Single(world.Audit);
        Assert.Equal("wms.settings.updated", action);
        Assert.Equal("Automatic", fields["assignmentModes.Putaway"]);
        Assert.Equal("Manual", fields["assignmentModes.Count"]);
        Assert.Equal("15", fields["signalLostMinutes"]);
        Assert.False(fields.ContainsKey("inactivityMinutes"));
        Assert.Contains("save", world.Log);
    }

    [Fact]
    public async Task AMissingTypeKeepsItsModeAndTheVersionMovesOnce()
    {
        var (world, store) = Arrange();
        await Update(world, store).HandleAsync(Command(0, null, null, ("Putaway", "Automatic"), ("Count", "Manual")), Ct);

        var dto = await Update(world, store).HandleAsync(Command(1, null, 60, ("Putaway", "Free")), Ct);

        Assert.Equal(2, dto.Version);
        Assert.Equal("Manual", dto.AssignmentModes.Single(mode => mode.Type == "Count").Mode);
        Assert.Equal("Free", dto.AssignmentModes.Single(mode => mode.Type == "Putaway").Mode);
        Assert.Equal(60, dto.InactivityMinutes);
    }

    [Fact]
    public async Task RepeatingTheSameValuesKeepsTheVersionAndDoesNotAudit()
    {
        var (world, store) = Arrange();
        await Update(world, store).HandleAsync(Command(0, 10, 30, ("Count", "Manual")), Ct);
        world.Audit.Clear();

        var dto = await Update(world, store).HandleAsync(Command(1, 10, 30, ("Count", "Manual"), ("Move", "Free")), Ct);

        Assert.Equal(1, dto.Version);
        Assert.Empty(world.Audit);
    }

    // Revisión I-1: un tipo sin fila puesto en su valor por defecto no escribe nada. Dos PUT así a la vez no suben la versión, así que
    // si los dos insertaran la fila el segundo chocaría con la PK.
    [Fact]
    public async Task SettingATypeToItsDefaultWithoutARowWritesNoRow()
    {
        var (world, store) = Arrange();
        await Update(world, store).HandleAsync(Command(0, null, null, ("Count", "Manual")), Ct);

        var dto = await Update(world, store).HandleAsync(Command(1, null, null, ("Move", "Free"), ("Replenish", "Free")), Ct);

        Assert.Equal(1, dto.Version);
        Assert.Equal([WarehouseTaskType.Count], store.Modes.Select(row => row.TaskType));
        Assert.Equal("Free", dto.AssignmentModes.Single(mode => mode.Type == "Move").Mode);
    }

    [Fact]
    public async Task ATypeWithARowGoingBackToItsDefaultKeepsItsRow()
    {
        var (world, store) = Arrange();
        await Update(world, store).HandleAsync(Command(0, null, null, ("Count", "Manual")), Ct);

        var dto = await Update(world, store).HandleAsync(Command(1, null, null, ("Count", "Free")), Ct);

        Assert.Equal(2, dto.Version);
        Assert.Equal(TaskAssignmentMode.Free, Assert.Single(store.Modes).Mode);
    }

    [Fact]
    public async Task AStaleVersionIs412AndChangesNothing()
    {
        var (world, store) = Arrange();
        await Update(world, store).HandleAsync(Command(0, null, null, ("Count", "Manual")), Ct);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Update(world, store).HandleAsync(Command(0, null, null, ("Count", "Automatic")), Ct));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(TaskAssignmentMode.Manual, Assert.Single(store.Modes).Mode);
    }

    [Fact]
    public async Task ItNeedsTaskManage()
    {
        var (world, store) = Arrange();
        world.Permissions.Remove(WmsPermissions.TaskManage);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Update(world, store).HandleAsync(Command(0), Ct));
    }

    [Fact]
    public async Task AnInvalidBodyIsAValidationError()
    {
        var (world, store) = Arrange();

        await Assert.ThrowsAsync<ValidationException>(() => Update(world, store).HandleAsync(Command(0, 1), Ct));
        Assert.Null(store.Row);
    }
}
