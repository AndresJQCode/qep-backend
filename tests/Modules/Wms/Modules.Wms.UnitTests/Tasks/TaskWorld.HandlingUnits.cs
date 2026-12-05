using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Las placas (spec T7 §5.3): el mundo de las pruebas de tareas no empaca, así que no hay ninguna.</summary>
internal sealed partial class TaskWorld
{
    public List<HandlingUnit> HandlingUnits { get; } = [];

    public IHandlingUnitRepository HandlingUnitRepository() => new FakeHandlingUnits(this);

    public HandlingUnitPutawayMover HandlingUnitMover() => new(HandlingUnitRepository(), Ledger(), UnitOfWork());

    public IOutboundOrderRepository OutboundRepository() => new FakeOutbound(this);

    /// <summary>Las pruebas de tareas no tienen Pack: el planificador no se alcanza.</summary>
    public PackCancellationResync PackResync() => new(new FakeOutbound(this), null!, null!, null!, null!, null!);

    /// <summary>Tampoco tienen Exchange: lo que suelta su cancelación no se alcanza.</summary>
    public ExchangeCancellationReleaser ExchangeReleaser() => new(new FakeOutbound(this), null!, null!, null!, null!, null!, null!, null!, null!);

    private HandlingUnitDtoComposer HandlingUnitComposer() =>
        new(new FakeHandlingUnits(this), new FakeWarehouses(this), new FakeCatalog(this), new FakeLots(this), new FakeTasks(this), new FakeIncidents(this), SerialUnits());

    private sealed class FakeHandlingUnits(TaskWorld world) : IHandlingUnitRepository
    {
        public void Add(HandlingUnit unit) => world.HandlingUnits.Add(unit);

        public Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.HandlingUnits.Exists(unit => unit.TenantId == tenantId && unit.Id == id));

        public Task<HandlingUnit?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.HandlingUnits.Find(unit => unit.TenantId == tenantId && unit.Id == id));

        public Task<HandlingUnit?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.HandlingUnits.Find(unit => unit.TenantId == tenantId && unit.Id == id));

        public Task<HandlingUnit?> FindByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
            Task.FromResult(world.HandlingUnits.Find(unit => unit.TenantId == tenantId && unit.Code == code));

        public Task<IReadOnlyList<HandlingUnit>> ListBySourceAsync(
            Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HandlingUnit>>(
                [.. world.HandlingUnits.Where(unit => unit.TenantId == tenantId && unit.SourceType == sourceType && unit.SourceId == sourceId)]);

        public Task<IReadOnlyDictionary<Guid, int>> CountLiveBySourceAsync(
            Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(
                world.HandlingUnits
                    .Where(unit => unit.TenantId == tenantId && unit.SourceType == sourceType && unit.SourceId is { } id && sourceIds.Contains(id)
                        && unit.Status != HandlingUnitStatus.Closed)
                    .GroupBy(unit => unit.SourceId!.Value)
                    .ToDictionary(group => group.Key, group => group.Count()));

        public Task<IReadOnlyDictionary<Guid, int>> CountBySourceAsync(
            Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(
                world.HandlingUnits
                    .Where(unit => unit.TenantId == tenantId && unit.SourceType == sourceType && unit.SourceId is { } id && sourceIds.Contains(id))
                    .GroupBy(unit => unit.SourceId!.Value)
                    .ToDictionary(group => group.Key, group => group.Count()));

        public Task<IReadOnlyList<HandlingUnitContent>> ListContentsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HandlingUnitContent>>([]);

        public Task<IReadOnlyList<HandlingUnitStatusContent>> ListContentsByStatusAsync(
            Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HandlingUnitStatusContent>>([]);
    }
}
