using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>La hora pico de un día: la hora local con más viajes a la vez, medidos con la demanda (listo + lo que ocupan), no con la
/// cola de los operarios (DV-13).</summary>
public sealed class SimulationPeakHourTests
{
    private static readonly DateOnly Day = new(2026, 12, 6);

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2026, 12, 6, hour, minute, 0, TimeSpan.Zero);

    private static SimulationTrip Trip(
        DateTimeOffset readyAt, decimal busyMinutes = 10, bool withEquipment = false, decimal? pickingMinutes = null, int units = 1) =>
        new(
            [Guid.NewGuid()],
            [Guid.NewGuid()],
            withEquipment ? Guid.NewGuid() : null,
            null,
            0,
            readyAt,
            readyAt,
            readyAt,
            busyMinutes,
            pickingMinutes ?? busyMinutes,
            units);

    [Fact]
    public void ThePeakHourIsTheLocalHourWithMostSimultaneousTrips()
    {
        SimulationTrip[] trips =
        [
            Trip(Utc(10, 15)), Trip(Utc(10, 18)), Trip(Utc(10, 20)),
            Trip(Utc(15, 0)), Trip(Utc(15, 2)),
        ];

        var peak = SimulationPeakHour.Find(Day, trips, TimeZoneInfo.Utc)!;

        Assert.Equal((Utc(10), Utc(11), 3), (peak.Start, peak.End, peak.Trips));

        // En empate, la hora más temprana. Un viaje que termina cuando empieza otro no se solapa con él.
        var tie = SimulationPeakHour.Find(Day, [Trip(Utc(14)), Trip(Utc(14, 10)), Trip(Utc(9))], TimeZoneInfo.Utc)!;
        Assert.Equal((Utc(9), 1), (tie.Start, tie.Trips));
    }

    [Fact]
    public void ATripThatCrossesTheHourCountsInBoth()
    {
        var peak = SimulationPeakHour.Find(Day, [Trip(Utc(9, 55), 20), Trip(Utc(10, 5))], TimeZoneInfo.Utc)!;

        Assert.Equal((Utc(10), 2), (peak.Start, peak.Trips));
    }

    [Fact]
    public void NeededCountsTheDemandNotTheQueue()
    {
        // El simulador los pone en cola (StartedAt), pero los tres estaban listos a la vez.
        SimulationTrip[] trips =
        [
            Trip(Utc(8)) with { StartedAt = Utc(8) },
            Trip(Utc(8)) with { StartedAt = Utc(8, 10) },
            Trip(Utc(8)) with { StartedAt = Utc(8, 20) },
        ];

        Assert.Equal(3, SimulationPeakHour.Find(Day, trips, TimeZoneInfo.Utc)!.Trips);
    }

    [Fact]
    public void EquipmentTripsOnlyCountTripsWithEquipment()
    {
        var peak = SimulationPeakHour.Find(
            Day, [Trip(Utc(8), withEquipment: true), Trip(Utc(8)), Trip(Utc(8), withEquipment: true)], TimeZoneInfo.Utc)!;

        Assert.Equal((3, 2), (peak.Trips, peak.EquipmentTrips));
    }

    [Fact]
    public void SortingUnitsAreThoseWhosePickingEndsInTheHour()
    {
        SimulationTrip[] trips =
        [
            Trip(Utc(8, 10), 10, units: 5),
            Trip(Utc(8, 15), 10, units: 7),
            Trip(Utc(8, 55), 30, units: 100),
        ];

        Assert.Equal(12, SimulationPeakHour.Find(Day, trips, TimeZoneInfo.Utc)!.SortingUnits);
    }

    [Fact]
    public void ThePeakHourFollowsTheWarehouseZone()
    {
        var bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

        var peak = SimulationPeakHour.Find(Day, [Trip(Utc(15, 30))], bogota)!;

        Assert.Equal((Utc(15), Utc(16)), (peak.Start, peak.End));
        Assert.Equal(10, TimeZoneInfo.ConvertTime(peak.Start, bogota).Hour);
    }

    [Fact]
    public void ADayWithoutTripsHasNoPeak() => Assert.Null(SimulationPeakHour.Find(Day, [], TimeZoneInfo.Utc));
}
