using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) M-1 y M-4: el orden de las paradas de un viaje y cuántos metros camina.</summary>
public sealed class PickRoutesTests
{
    private static readonly RoutePoint Depot = new(0, 0);
    private static readonly Dictionary<Guid, RouteAisle> NoAisles = [];

    private static RouteStop Stop(string path, decimal x, decimal z, Guid? aisle = null) =>
        new(Guid.NewGuid(), path, new RoutePoint(x, z), aisle ?? Guid.NewGuid(), null, 1, false);

    private static List<RouteStop> Scattered(int count, int seed) =>
        [.. Enumerable.Range(1, count).Select(i => Stop($"B/{i:D3}", (i * (37 + seed)) % 101, (i * (53 + seed)) % 97))];

    [Fact]
    public void PathVisitsInOrdinalPathOrder()
    {
        var second = Stop("BOG/B/2", 1, 0);
        var first = Stop("BOG/B/10", 2, 0);
        var last = Stop("BOG/a/1", 3, 0);

        var ordered = PickRoutes.ByPath([last, second, first, second]);

        Assert.Equal(["BOG/B/10", "BOG/B/2", "BOG/a/1"], ordered.Select(stop => stop.Path));
    }

    [Fact]
    public void SShapeTraversesEveryVisitedAisleEndToEndAlternating()
    {
        var near = new RouteAisle(Guid.NewGuid(), new RoutePoint(2, 5), new RoutePoint(2, 0), new RoutePoint(2, 10));
        var far = new RouteAisle(Guid.NewGuid(), new RoutePoint(6, 5), new RoutePoint(6, 0), new RoutePoint(6, 10));
        var unvisited = new RouteAisle(Guid.NewGuid(), new RoutePoint(4, 5), new RoutePoint(4, 0), new RoutePoint(4, 10));
        var aisles = new[] { near, far, unvisited }.ToDictionary(aisle => aisle.Key);
        var stops = new[] { Stop("B/2", 6, 5, far.Key), Stop("B/1", 2, 3, near.Key) };

        var waypoints = PickRoutes.SShape(stops, aisles);

        Assert.Equal([near.Low, near.High, far.High, far.Low], waypoints);
        Assert.Equal(32m, PickRoutes.Distance(PickRouteKind.SShape, Depot, stops, aisles));
    }

    [Fact]
    public void TwoOptNeverLengthensTheNearestNeighbourTour()
    {
        var improved = 0;
        for (var seed = 0; seed < 20; seed++)
        {
            var stops = Scattered(12, seed);
            var nearest = PickRoutes.NearestNeighbour(Depot, stops);
            var better = PickRoutes.TwoOpt(Depot, nearest);

            var before = PickRoutes.Length(Depot, nearest.Select(stop => stop.Point));
            var after = PickRoutes.Length(Depot, better.Select(stop => stop.Point));

            Assert.True(after <= before);
            Assert.Equal(stops.Count, better.Select(stop => stop.LocationId).Distinct().Count());
            Assert.Equal(after, PickRoutes.Distance(PickRouteKind.Shortest, Depot, stops, NoAisles));
            improved += after < before ? 1 : 0;
        }

        Assert.True(improved > 0);
    }

    [Fact]
    public void DistanceIsRectilinearAndRoundTripFromTheDepot()
    {
        var stop = Stop("B/1", 3, 4);

        Assert.Equal(14m, PickRoutes.Distance(PickRouteKind.Path, Depot, [stop], NoAisles));
        Assert.Equal(14m, PickRoutes.Distance(PickRouteKind.Shortest, Depot, [stop, stop], NoAisles));
        Assert.Equal(0m, PickRoutes.Distance(PickRouteKind.Path, Depot, [], NoAisles));
    }

    [Fact]
    public void TiesBreakByPathSoTheResultIsStable()
    {
        var first = Stop("B/1", 5, 0);
        var second = Stop("B/2", 0, 5);
        var third = Stop("B/3", 5, 5);

        var forward = PickRoutes.Shortest(Depot, [first, second, third]);
        var backward = PickRoutes.Shortest(Depot, [third, second, first]);

        Assert.Equal(forward, backward);
        Assert.Equal("B/1", forward[0].Path);
    }
}
