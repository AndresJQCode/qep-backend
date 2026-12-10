namespace Modules.Wms.Application;

/// <summary>
/// La corrida entera de una simulación, puro: la línea base y una corrida por tamaño de grupo, cada una día por día. Mira la cancelación
/// antes de cada día de cada corrida (también de la línea base): con el tope de pedidos el cálculo dura, y una pantalla que ya se fue no
/// debe seguirlo pagando.
/// </summary>
internal static class SimulationBatch
{
    public static (SimulationRunDto Baseline, IReadOnlyList<SimulationRunDto> Runs) Run(
        SimulationSetup setup,
        IReadOnlyList<SimulationDay> days,
        IReadOnlyList<int>? groupSizes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(days);

        var baseline = SimulationRecommender.Combine(
            setup, Days(day => WarehouseSimulator.Baseline(setup, day)), baseline: true);
        List<SimulationRunDto> runs =
        [
            .. WarehouseSimulator.GroupSizes(setup.Mode, groupSizes)
                .Select(size => SimulationRecommender.Combine(setup, Days(day => WarehouseSimulator.Run(setup, day, size)), baseline: false)),
        ];
        return (baseline, runs);

        List<DayRun> Days(Func<SimulationDay, DayRun> simulate) =>
        [
            .. days.Select(day =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return simulate(day);
            }),
        ];
    }
}
