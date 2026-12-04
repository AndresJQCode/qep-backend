using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T4b §5.2 (D-2): una placa está lista si está en el muelle y abierta, tiene saldo y todo es <c>Received</c>, y no espera
/// ninguna novedad (salvo la que se está resolviendo), mirando el contenido de antes más lo que el hecho va a asentar.</summary>
public sealed class HandlingUnitPutawayPlannerTests
{
    private static readonly Guid Dock = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Bin = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static bool Ready(
        IEnumerable<(StockStatus, decimal)> before,
        IEnumerable<(StockStatus, decimal)> delta,
        HandlingUnitStatus status = HandlingUnitStatus.Active,
        Guid? location = null,
        IReadOnlyCollection<Guid>? incidents = null,
        Guid? resolving = null) =>
        HandlingUnitPutawayPlanner.IsReady(status, location ?? Dock, Dock, before, delta, incidents ?? [], resolving);

    [Fact]
    public void OnlyReceivedAtTheDockIsReady()
    {
        Assert.True(Ready([], [(StockStatus.Received, 6)], HandlingUnitStatus.Building));
        Assert.True(Ready([(StockStatus.Received, 4)], [(StockStatus.Received, 2)]));
        // Cuarentena adentro, fuera del muelle o cerrada: no.
        Assert.False(Ready([(StockStatus.Received, 4)], [(StockStatus.Quarantine, 1)]));
        Assert.False(Ready([(StockStatus.Received, 4)], [], location: Bin));
        Assert.False(Ready([(StockStatus.Received, 4)], [], HandlingUnitStatus.Closed));
    }

    [Fact]
    public void OpenIncidentMakesItNotReady()
    {
        Assert.False(Ready([(StockStatus.Received, 4)], [], incidents: [Guid.NewGuid()]));
    }

    [Fact]
    public void TheIncidentBeingResolvedDoesNotCount()
    {
        var resolving = Guid.NewGuid();

        // Aceptar el sobrante: sale de cuarentena y entra Received en la misma placa; su novedad es la única abierta.
        Assert.True(Ready(
            [(StockStatus.Received, 6), (StockStatus.Quarantine, 3)],
            [(StockStatus.Quarantine, -3), (StockStatus.Received, 3)],
            incidents: [resolving],
            resolving: resolving));
        Assert.False(Ready(
            [(StockStatus.Received, 6), (StockStatus.Quarantine, 3)],
            [(StockStatus.Quarantine, -3), (StockStatus.Received, 3)],
            incidents: [resolving, Guid.NewGuid()],
            resolving: resolving));
    }

    [Fact]
    public void EmptyAfterReturnIsNotReady()
    {
        var resolving = Guid.NewGuid();

        Assert.False(Ready([(StockStatus.Quarantine, 3)], [(StockStatus.Quarantine, -3)], incidents: [resolving], resolving: resolving));
    }
}
