using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Warehousing;

/// <summary>422 de una simulación cuyo conjunto pasa el tope (spec 2026-12-07 §3.4, M-9). Lleva los topes (DV-6) para que el texto los
/// diga. <c>lines</c> es nulo cuando ya los pedidos pasan el tope: las líneas no se leen.</summary>
public sealed class SimulationTooLargeException(int orders, int? lines, int maxOrders, int maxLines)
    : DomainException(WmsErrorCodes.SimulationTooLarge, "El conjunto tiene demasiados pedidos o líneas para simularlo."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["orders"] = orders,
        ["lines"] = lines,
        ["maxOrders"] = maxOrders,
        ["maxLines"] = maxLines,
    };
}
