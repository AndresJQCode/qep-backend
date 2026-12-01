using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.4 y §7.2: la tolerancia y la duración máxima del tenant viven en <c>wms.settings</c>, salen en
/// <c>GET /settings</c> y las cambia <c>PUT /settings/shifts</c>, con dobles en memoria.</summary>
public sealed class ShiftSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private sealed class Store
    {
        public WmsSettings? Row { get; set; }
    }

    private sealed class FakeSettings(Store store) : IWmsSettingsRepository
    {
        public Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(store.Row);

        public Task<WmsSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(store.Row);

        public void Add(WmsSettings settings) => store.Row = settings;
    }

    private sealed class NoModes : ITaskAssignmentModeRepository
    {
        public Task<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>>(new Dictionary<WarehouseTaskType, TaskAssignmentMode>());

        public Task<IReadOnlyList<TaskAssignmentModeSetting>> ListForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskAssignmentModeSetting>>([]);

        public void Add(TaskAssignmentModeSetting setting) => throw new InvalidOperationException("The shift section never writes modes.");
    }

    private static UpdateShiftSettingsHandler Update(TaskWorld world, Store store) =>
        new(world.Context(), world.Authorization, new FakeSettings(store), new NoModes(), world.UnitOfWork(), world.Recorder(), world.Clock(),
            new UpdateShiftSettingsValidator());

    [Fact]
    public void ShiftSettingsHaveTheOwnerDefaultsAndRanges()
    {
        var settings = WmsSettings.Create(TaskWorld.Tenant, Now);

        Assert.Equal((30, 600), ((int)settings.ShiftGraceMinutes, (int)settings.MaxShiftMinutes));
        Assert.True(settings.SetShiftLimits(45, 480));
        Assert.False(settings.SetShiftLimits(45, 480));
        Assert.Equal((45, 480), ((int)settings.ShiftGraceMinutes, (int)settings.MaxShiftMinutes));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetShiftLimits(121, 480));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetShiftLimits(30, 59));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetShiftLimits(30, 961));
    }

    [Fact]
    public void TheDefaultsTravelWithoutARow()
    {
        Assert.Equal((30, 600), ((int)WmsSettingsDto.Defaults.ShiftGraceMinutes, (int)WmsSettingsDto.Defaults.MaxShiftMinutes));
    }

    [Fact]
    public void OutOfRangeValuesNameTheirField()
    {
        var result = new UpdateShiftSettingsValidator().Validate(new UpdateShiftSettingsCommand(TaskWorld.Tenant, -1, 961, 0));

        Assert.Equal(["maxShiftMinutes", "shiftGraceMinutes"], result.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal));
        Assert.True(new UpdateShiftSettingsValidator().Validate(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 0, 60, 0)).IsValid);
        Assert.True(new UpdateShiftSettingsValidator().Validate(new UpdateShiftSettingsCommand(TaskWorld.Tenant, null, null, 3)).IsValid);
    }

    [Fact]
    public async Task VersionZeroCreatesTheRowAndAuditsOnlyWhatChanged()
    {
        var (world, store) = (new TaskWorld(), new Store());

        var dto = await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, null, 0), Ct);

        Assert.Equal((1L, 45, 600), (dto.Version, (int)dto.ShiftGraceMinutes, (int)dto.MaxShiftMinutes));
        var (action, fields) = Assert.Single(world.Audit);
        Assert.Equal("wms.settings.updated", action);
        Assert.Equal("45", fields["shiftGraceMinutes"]);
        Assert.False(fields.ContainsKey("maxShiftMinutes"));
    }

    [Fact]
    public async Task AMissingValueKeepsItsValueAndTheVersionMovesOnce()
    {
        var (world, store) = (new TaskWorld(), new Store());
        await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, null, 0), Ct);

        var dto = await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, null, 480, 1), Ct);

        Assert.Equal((2L, 45, 480), (dto.Version, (int)dto.ShiftGraceMinutes, (int)dto.MaxShiftMinutes));
    }

    [Fact]
    public async Task RepeatingTheSameValuesKeepsTheVersionAndDoesNotAudit()
    {
        var (world, store) = (new TaskWorld(), new Store());
        await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, 480, 0), Ct);
        world.Audit.Clear();

        var dto = await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, 480, 1), Ct);

        Assert.Equal(1, dto.Version);
        Assert.Empty(world.Audit);
    }

    [Fact]
    public async Task AStaleVersionIs412()
    {
        var (world, store) = (new TaskWorld(), new Store());
        await Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, null, 0), Ct);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 60, null, 0), Ct));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(45, store.Row!.ShiftGraceMinutes);
    }

    [Fact]
    public async Task ItNeedsTaskManage()
    {
        var (world, store) = (new TaskWorld(), new Store());
        world.Permissions.Remove(WmsPermissions.TaskManage);

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 45, null, 0), Ct));
        Assert.Null(store.Row);
    }

    [Fact]
    public async Task AnInvalidCommandNeverReachesTheRow()
    {
        var (world, store) = (new TaskWorld(), new Store());

        await Assert.ThrowsAsync<ValidationException>(() =>
            Update(world, store).HandleAsync(new UpdateShiftSettingsCommand(TaskWorld.Tenant, 121, null, 0), Ct));
        Assert.Null(store.Row);
    }
}
