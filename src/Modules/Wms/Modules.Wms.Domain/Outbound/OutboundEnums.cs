// «Short» es el nombre del estado en el contrato HTTP y en la base (spec T5 §5.2): CA1720 lo confunde con el tipo System.Int16.
#pragma warning disable CA1720
namespace Modules.Wms.Domain.Outbound;

/// <summary>Los estados del pedido de salida (spec T5 §5.2; <c>Picking</c> y <c>Picked</c>, T6 §5.11). Se persisten por nombre: un valor
/// nuevo va al final y en <c>CK_outbound_orders_status</c>.</summary>
public enum OutboundOrderStatus
{
    /// <summary>Sin asignar todavía, o asignándose: alguna línea espera un reabastecimiento.</summary>
    Pending,

    /// <summary>Todas las líneas tienen todo su stock apartado en ubicaciones de picking.</summary>
    Allocated,

    /// <summary>Tras asignar, alguna línea tiene cantidad que ni está apartada ni viene en un reabastecimiento.</summary>
    Short,

    Cancelled,

    /// <summary>Algo del pedido salió del bin: está en la mano de un operario o ya en empaque, sin todo entregado (T6 §5.11).</summary>
    Picking,

    /// <summary>Todas las líneas activas están entregadas en empaque (<c>picked = requested</c>): listo para T7.</summary>
    Picked,

    /// <summary>T7 §5.4: el empaque terminó (<c>finish</c>) y todo el pedido está en placas. Estado guardado: ningún recálculo lo baja.</summary>
    Packed,

    /// <summary>T7 §5.7 (D-24): todas las placas del pedido están en un carril de despacho (el <c>Stage</c> cerró <c>Done</c>). Estado guardado.</summary>
    Staged,

    /// <summary>T7 §5.8: el pedido salió de la bodega (despacho). Terminal: no se cancela.</summary>
    Shipped,
}

public enum OutboundLineStatus
{
    Pending,
    Allocated,
    Awaiting,
    Short,
    Cancelled,
}

/// <summary>Quién liberó el pedido: el supervisor desde la consola o una regla por fuente.</summary>
public enum OutboundReleaseVia
{
    Supervisor,
    Rule,
}

public enum OutboundReleaseMode
{
    Manual,
    Auto,
}

public enum OutboundAllocationMode
{
    Rules,
    Supervisor,
}

public enum OutboundAction
{
    Allocate,
    Cancel,

    /// <summary>T7 §5.8: despachar las placas del pedido.</summary>
    Dispatch,

    /// <summary>T7 §5.9: renunciar a lo que falta y seguir con lo que hay (sólo con el despacho parcial encendido).</summary>
    AcceptShort,
}

/// <summary>Las cinco fuentes del pedido (los nombres de <c>OrderSource</c> de Quotations, que el WMS no referencia).</summary>
public static class OutboundSources
{
    public static IReadOnlyList<string> All { get; } = ["Manual", "Shopify", "Store", "Quotation", "Wholesale"];

    public static bool TryParse(string? value, out string source)
    {
        source = All.FirstOrDefault(known => string.Equals(known, value, StringComparison.Ordinal)) ?? string.Empty;
        return source.Length > 0;
    }
}
