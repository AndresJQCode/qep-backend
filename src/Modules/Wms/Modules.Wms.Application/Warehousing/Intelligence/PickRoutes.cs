namespace Modules.Wms.Application;

/// <summary>Cómo se ordena un viaje: <c>Path</c> es lo que la bodega hace hoy (la línea base) y no se pide por la API.</summary>
internal enum PickRouteKind
{
    Path,
    SShape,
    Shortest,
}

/// <summary>
/// Las rutas de un viaje (spec 2026-12-07, M-1 y M-4). La distancia es rectilínea entre puntos del plano: no modela obstáculos, sentido
/// de pasillo ni altura. Todo orden se desempata por <c>Path</c> para que el resultado no dependa del orden de llegada.
/// </summary>
internal static class PickRoutes
{
    public static decimal Between(RoutePoint from, RoutePoint to) => Math.Abs(from.X - to.X) + Math.Abs(from.Z - to.Z);

    /// <summary>El recorrido por los puntos en orden, saliendo del depósito y volviendo a él.</summary>
    public static decimal Length(RoutePoint depot, IEnumerable<RoutePoint> waypoints)
    {
        ArgumentNullException.ThrowIfNull(waypoints);

        var total = 0m;
        var current = depot;
        foreach (var point in waypoints)
        {
            total += Between(current, point);
            current = point;
        }

        return total + Between(current, depot);
    }

    /// <summary>La distancia del viaje; las paradas son las ubicaciones distintas.</summary>
    public static decimal Distance(
        PickRouteKind kind, RoutePoint depot, IReadOnlyCollection<RouteStop> stops, IReadOnlyDictionary<Guid, RouteAisle> aisles) =>
        Length(
            depot,
            kind switch
            {
                PickRouteKind.SShape => SShape(stops, aisles),
                PickRouteKind.Shortest => Shortest(depot, stops).Select(stop => stop.Point),
                _ => ByPath(stops).Select(stop => stop.Point),
            });

    public static IReadOnlyList<RouteStop> ByPath(IEnumerable<RouteStop> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        return
        [
            .. stops
                .DistinctBy(stop => stop.LocationId)
                .OrderBy(stop => stop.Path, StringComparer.Ordinal)
                .ThenBy(stop => stop.LocationId),
        ];
    }

    /// <summary>Los puntos de un recorrido en S: cada pasillo visitado se camina entero, alternando el sentido.</summary>
    public static IReadOnlyList<RoutePoint> SShape(IEnumerable<RouteStop> stops, IReadOnlyDictionary<Guid, RouteAisle> aisles)
    {
        ArgumentNullException.ThrowIfNull(aisles);

        var visited = ByPath(stops)
            .Select(stop => stop.AisleKey)
            .Distinct()
            .Select(key => aisles[key])
            .OrderBy(aisle => aisle.Center.X)
            .ThenBy(aisle => aisle.Center.Z)
            .ToList();
        return
        [
            .. visited.SelectMany((aisle, index) => index % 2 == 0
                ? new[] { aisle.Low, aisle.High }
                : [aisle.High, aisle.Low]),
        ];
    }

    public static IReadOnlyList<RouteStop> Shortest(RoutePoint depot, IEnumerable<RouteStop> stops)
    {
        var nearest = NearestNeighbour(depot, stops);
        return nearest.Count > SimulationAssumptions.MaxTwoOptStops ? nearest : TwoOpt(depot, nearest);
    }

    public static IReadOnlyList<RouteStop> NearestNeighbour(RoutePoint depot, IEnumerable<RouteStop> stops)
    {
        var pending = ByPath(stops).ToList();
        var tour = new List<RouteStop>(pending.Count);
        var current = depot;
        while (pending.Count > 0)
        {
            // Sólo una distancia estrictamente menor desplaza al elegido: el empate queda con el Path más bajo.
            var best = 0;
            for (var index = 1; index < pending.Count; index++)
            {
                if (Between(current, pending[index].Point) < Between(current, pending[best].Point))
                {
                    best = index;
                }
            }

            current = pending[best].Point;
            tour.Add(pending[best]);
            pending.RemoveAt(best);
        }

        return tour;
    }

    /// <summary>Invierte tramos mientras alguno acorte el recorrido. Las sumas son <c>decimal</c> exactas, así que termina.</summary>
    public static IReadOnlyList<RouteStop> TwoOpt(RoutePoint depot, IReadOnlyList<RouteStop> tour)
    {
        ArgumentNullException.ThrowIfNull(tour);

        var order = tour.ToList();
        var improved = true;
        while (improved)
        {
            improved = false;
            for (var start = 0; start < order.Count - 1; start++)
            {
                for (var end = start + 1; end < order.Count; end++)
                {
                    var before = start == 0 ? depot : order[start - 1].Point;
                    var after = end == order.Count - 1 ? depot : order[end + 1].Point;
                    var delta = Between(before, order[end].Point) + Between(order[start].Point, after)
                        - Between(before, order[start].Point) - Between(order[end].Point, after);
                    if (delta < 0)
                    {
                        order.Reverse(start, end - start + 1);
                        improved = true;
                    }
                }
            }
        }

        return order;
    }
}
