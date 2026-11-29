namespace Modules.Wms.Domain.Tasks;

/// <summary>El proceso que creó la tarea. Se persiste por nombre; no se renombra.</summary>
public enum TaskSourceType
{
    Manual,

    /// <summary>La creó una novedad (el <c>Count</c> de verificación): <c>SourceId</c> es la novedad que la originó.</summary>
    Incident,

    /// <summary>La generó una recepción confirmada (el almacenamiento dirigido): <c>SourceId</c> es la recepción.</summary>
    Receipt,

    /// <summary>La generó la asignación de un pedido de salida (el <c>Replenish</c>): <c>SourceId</c> es el pedido de salida (spec T5 §5.5).</summary>
    OutboundOrder,
}
