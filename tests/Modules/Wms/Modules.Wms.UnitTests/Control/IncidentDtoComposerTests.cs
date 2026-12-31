using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Control;

public sealed class IncidentDtoComposerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string CountNote = "Se esperaban 8 y se contaron 5.";
    private const string StaleNote = "El saldo cambió desde el conteo: había 8 y ahora hay 7.";

    // Una novedad de 8 esperados contra 5 contados, con la nota del sistema y la del rechazo, que repiten lo esperado.
    private static Incident Rejected(TaskWorld world, IncidentType type)
    {
        var incident = Incident.Report(
            TaskWorld.Tenant,
            "NOV-20261126-0001",
            world.Warehouse.Id,
            world.Owner,
            type,
            new IncidentSubject(null, null, world.From, TaskWorld.Variant, null, StockStatus.Available, 8, 5),
            CountNote,
            null,
            null,
            [],
            TaskWorld.Member,
            TaskWorld.Device,
            null,
            TaskWorld.Start,
            TaskWorld.Start);
        if (type == IncidentType.CountVariance)
        {
            incident.RejectByAdjustment(Guid.Empty, StaleNote, TaskWorld.Start);
        }

        return incident;
    }

    // CA-1: ni la fila ni la ficha de una diferencia de conteo dicen lo que se esperaba; lo contado sí.
    [Fact]
    public async Task WithoutStockReadACountVarianceHidesWhatWasExpected()
    {
        var world = new TaskWorld();
        var incident = Rejected(world, IncidentType.CountVariance);

        var row = Assert.Single(await world.IncidentComposer().ComposeSummariesAsync(TaskWorld.Tenant, [incident], Ct));
        var detail = await world.IncidentComposer().ComposeAsync(incident, Ct);

        Assert.Null(row.ExpectedQty);
        Assert.Equal(5m, row.ActualQty);
        Assert.Null(detail.ExpectedQty);
        Assert.Equal(5m, detail.ActualQty);
        Assert.Null(detail.Note);
        Assert.Null(detail.ResolutionNote);
    }

    [Fact]
    public async Task WithStockReadACountVarianceIsComplete()
    {
        var world = new TaskWorld();
        world.Permissions.Add(WmsPermissions.StockRead);
        var incident = Rejected(world, IncidentType.CountVariance);

        var row = Assert.Single(await world.IncidentComposer().ComposeSummariesAsync(TaskWorld.Tenant, [incident], Ct));
        var detail = await world.IncidentComposer().ComposeAsync(incident, Ct);

        Assert.Equal(8m, row.ExpectedQty);
        Assert.Equal(8m, detail.ExpectedQty);
        Assert.Equal(CountNote, detail.Note);
        Assert.Equal(StaleNote, detail.ResolutionNote);
    }

    // Lo esperado de las otras novedades es lo planeado de su línea, no el saldo.
    [Fact]
    public async Task OtherIncidentsKeepTheirExpectedQuantity()
    {
        var world = new TaskWorld();
        var incident = Rejected(world, IncidentType.ShortMove);

        var row = Assert.Single(await world.IncidentComposer().ComposeSummariesAsync(TaskWorld.Tenant, [incident], Ct));
        var detail = await world.IncidentComposer().ComposeAsync(incident, Ct);

        Assert.Equal(8m, row.ExpectedQty);
        Assert.Equal(8m, detail.ExpectedQty);
        Assert.Equal(CountNote, detail.Note);
    }
}
