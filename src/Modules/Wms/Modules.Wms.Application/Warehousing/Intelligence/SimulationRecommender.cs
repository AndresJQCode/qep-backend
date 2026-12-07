namespace Modules.Wms.Application;

/// <summary>Junta los días de una corrida (spec 2026-12-07, M-21) y elige el tamaño de grupo recomendado (M-14). Puro.</summary>
internal static class SimulationRecommender
{
    /// <summary><paramref name="days"/> son los días con pedidos, todos de la misma corrida. Distancia, minutos y grupos se promedian;
    /// líneas por hora, cumplimiento, reparto y tamaño promedio salen del total; viajes, líneas de cada operario y pedidos faltantes se
    /// suman. La línea base (<paramref name="baseline"/>) no arma grupos, así que no los lleva.</summary>
    public static SimulationRunDto Combine(SimulationSetup setup, IReadOnlyList<DayRun> days, bool baseline)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(days);
        ArgumentOutOfRangeException.ThrowIfZero(days.Count);

        var groupSize = days[0].GroupSize;
        var rulesBroken = days.Sum(day => day.RulesBroken);
        var reasons = WarehouseSimulator.OrderReasons(days.SelectMany(day => day.DiscardReasons));
        if (reasons.Count > 0)
        {
            return new SimulationRunDto(groupSize, null, null, null, null, null, [], rulesBroken, true, reasons, null, null, null);
        }

        var minutes = days.Sum(day => day.PickingMinutes + day.SortingMinutes);
        var cutoffOrders = days.Sum(day => day.CutoffOrders);
        var operatorMinutes = days.Sum(day => day.OperatorLoad.Sum(item => item.Minutes));
        var load = days[0].OperatorLoad
            .Select((who, index) =>
            {
                var rows = days.Select(day => day.OperatorLoad[index]).ToList();
                var own = rows.Sum(row => row.Minutes);
                return new OperatorLoadDto(
                    who.MemberId,
                    who.Name,
                    rows.Sum(row => row.Trips),
                    rows.Sum(row => row.Lines),
                    Round(own / days.Count),
                    operatorMinutes == 0 ? 0m : Round(own * 100m / operatorMinutes));
            })
            .ToList();

        var groups = days.Sum(day => day.Groups);
        return new SimulationRunDto(
            groupSize,
            Round(days.Average(day => day.DistanceM)),
            Round(days.Average(day => day.PickingMinutes)),
            Round(days.Average(day => day.SortingMinutes)),
            minutes == 0 ? null : Round(days.Sum(day => day.Lines) * 60m / minutes),
            cutoffOrders == 0 ? null : Round(days.Sum(day => day.CutoffMet) * 100m / cutoffOrders),
            load,
            rulesBroken,
            false,
            [],
            baseline ? null : Round((decimal)groups / days.Count),
            baseline || groups == 0 ? null : Round((decimal)days.Sum(day => day.GroupedOrders) / groups),
            baseline ? null : LimitOf(setup, days));
    }

    /// <summary>La causa que más pedidos le quitó a los grupos; en empate, la primera de <see cref="WarehouseSimulator.LimitOrder"/>.</summary>
    private static SimulationLimitDto? LimitOf(SimulationSetup setup, IReadOnlyList<DayRun> days)
    {
        var missing = days
            .SelectMany(day => day.Shortfalls)
            .GroupBy(item => item.Key, StringComparer.Ordinal)
            .ToDictionary(cause => cause.Key, cause => cause.Sum(item => item.Value), StringComparer.Ordinal);
        // OrderByDescending es estable: el empate conserva el orden de LimitOrder.
        var code = WarehouseSimulator.LimitOrder.Where(missing.ContainsKey).OrderByDescending(cause => missing[cause]).FirstOrDefault();
        if (code is null)
        {
            return null;
        }

        var ofEquipment = code is not (WarehouseSimulator.MaxWait or WarehouseSimulator.SortingCapacity);
        return new SimulationLimitDto(code, ofEquipment && WarehouseSimulator.Candidates(setup) is [var capEquipment, ..] ? capEquipment.Name : null);
    }

    /// <summary>Entre las no descartadas, por los objetivos medibles en el orden del perfil; después menos minutos y grupo más chico.
    /// Compara los valores ya redondeados, los que la persona ve.</summary>
    public static int? Recommend(IReadOnlyList<SimulationRunDto> runs, IReadOnlyList<string> goals)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(goals);

        // Cada puntaje es «menor es mejor».
        var ordered = runs.Where(run => !run.Discarded).OrderBy(_ => 0);
        foreach (var goal in goals)
        {
            ordered = goal switch
            {
                "MeetCutoffs" => ordered.ThenBy(run => -(run.CutoffCompliancePct ?? 0m)),
                "ShortenTravel" => ordered.ThenBy(run => run.DistanceM),
                "BalanceWorkload" => ordered.ThenBy(Spread),
                "ShortenPickingTime" => ordered.ThenBy(run => run.PickingMinutes + run.SortingMinutes),
                "MoreLinesPerHour" => ordered.ThenBy(run => -(run.LinesPerHour ?? 0m)),
                "ShortenSortingTime" => ordered.ThenBy(run => run.SortingMinutes),
                // La congestión se mide como la maqueta: cuántos viajes se meten a los pasillos.
                "ReduceAisleCongestion" => ordered.ThenBy(run => run.OperatorLoad.Sum(item => item.Trips)),
                _ => ordered,
            };
        }

        return ordered
            .ThenBy(run => run.PickingMinutes + run.SortingMinutes)
            .ThenBy(run => run.GroupSize)
            .FirstOrDefault()
            ?.GroupSize;
    }

    private static decimal Spread(SimulationRunDto run) =>
        run.OperatorLoad.Count == 0
            ? 0m
            : run.OperatorLoad.Max(item => item.Minutes) - run.OperatorLoad.Min(item => item.Minutes);

    private static decimal Round(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
