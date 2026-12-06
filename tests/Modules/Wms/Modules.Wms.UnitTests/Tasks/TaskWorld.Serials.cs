using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Las series (spec serie): el mundo de las pruebas de tareas no tiene variantes por serie, así que no hay ninguna.</summary>
internal sealed partial class TaskWorld
{
    public static ISerialUnitRepository SerialUnits() => new FakeSerialUnits();

    public SerialResolver Serials() => new(new FakeProfiles(this), SerialUnits());

    private sealed class FakeSerialUnits : ISerialUnitRepository
    {
        public Task<IReadOnlyList<SerialUnit>> FindAsync(
            Guid tenantId, Guid variantId, IReadOnlyCollection<string> serials, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SerialUnit>>([]);

        public Task<IReadOnlySet<Guid>> ReentryLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

        public Task<IReadOnlyList<SerialInHand>> ListInHandAsync(Guid tenantId, Guid taskId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SerialInHand>>([]);

        public Task<IReadOnlyList<SerialUnit>> ListInHandlingUnitsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SerialUnit>>([]);

        public Task<IReadOnlyList<ShippedSerial>> ListShippedAsync(Guid tenantId, Guid outboundOrderId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShippedSerial>>([]);

        public Task<SerialSearchPage> SearchAsync(SerialSearch search, CancellationToken ct) => Task.FromResult(new SerialSearchPage([], 0));

        public void Add(SerialUnit unit) => throw new NotSupportedException("Las pruebas de tareas no registran series.");
    }
}
