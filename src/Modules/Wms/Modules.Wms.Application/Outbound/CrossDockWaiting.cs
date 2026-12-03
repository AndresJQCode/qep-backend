using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.Application;

/// <summary>Spec T8 §5.7 (D-11): lo cruzado espera cuando un <c>CrossDock</c> llevó algo a empaque hace más que el umbral de la bodega y el pedido
/// todavía no termina el empaque. Se calcula al leer, igual para el tablero y para el pedido.</summary>
public static class CrossDockWaiting
{
    /// <summary>Los estados de un pedido que no terminó el empaque.</summary>
    public static IReadOnlyList<OutboundOrderStatus> Statuses { get; } =
    [
        OutboundOrderStatus.Pending,
        OutboundOrderStatus.Allocated,
        OutboundOrderStatus.Short,
        OutboundOrderStatus.Picking,
        OutboundOrderStatus.Picked,
    ];

    /// <summary>Un <c>CrossDock</c> que cerró antes de esta hora ya superó el umbral.</summary>
    public static DateTimeOffset Cutoff(DateTimeOffset now, int maxWaitHours) => now.AddHours(-maxWaitHours);
}
