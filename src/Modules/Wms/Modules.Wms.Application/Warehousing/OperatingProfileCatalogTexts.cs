using System.Collections.ObjectModel;

namespace Modules.Wms.Application;

/// <summary>
/// Los textos de los catálogos del perfil operativo (spec 2026-12-07 §6): una clave de <c>OperatingProfileCatalog</c>, su texto en
/// español. Viven acá y no en la pantalla porque la tarjeta de frontend prohíbe escribir un texto de regla, objetivo o modalidad
/// allá. Cambiar un texto o agregar una clave no pide migración: las claves viven en el <c>jsonb</c> de cada versión.
/// </summary>
public static class OperatingProfileCatalogTexts
{
    public static IReadOnlyDictionary<string, string> Goals { get; } = Build(
        ("MeetCutoffs", "Cumplir los horarios de corte"),
        ("UrgentFirst", "Despachar primero los pedidos urgentes"),
        ("PickAccuracy", "Evitar errores de picking"),
        ("ShortenTravel", "Recorrer menos distancia"),
        ("CompleteOrders", "Despachar pedidos completos"),
        ("BalanceWorkload", "Repartir la carga entre los operarios"),
        ("UseEquipmentCapacity", "Aprovechar la capacidad de los equipos"));

    public static IReadOnlyDictionary<string, string> RuleGroups { get; } = Build(
        ("Products", "Productos"),
        ("Equipment", "Equipos"),
        ("Staff", "Personal"),
        ("Orders", "Pedidos"));

    public static IReadOnlyDictionary<string, string> Rules { get; } = Build(
        ("NoFragileUnderHeavy", "Un producto frágil nunca va debajo de uno pesado"),
        ("NoFragileWithBulky", "Los frágiles nunca van en el mismo contenedor que los voluminosos"),
        ("SpecialHandlingByQualifiedStaff", "Los productos de manejo especial sólo los recoge personal habilitado"),
        ("RespectEquipmentCapacity", "Nunca superar el peso ni el volumen máximo del equipo"),
        ("RespectEquipmentRestrictions", "Respetar las restricciones de cada equipo"),
        ("OperatorsOnlyInTheirZones", "Un operario sólo recoge en sus zonas habilitadas"),
        ("OperatorsOnlyWithTheirEquipment", "Un operario sólo usa los tipos de equipo en que está habilitado"),
        ("UrgentNeverWaitsForGroup", "Un pedido urgente nunca espera a que se complete un grupo"),
        ("NoGroupPastCutoff", "Ningún grupo se cierra después del horario de corte"));

    public static IReadOnlyDictionary<string, string> SplitPolicies { get; } = Build(
        ("SplitAny", "Cualquier pedido se puede dividir"),
        ("KeepUrgentWhole", "Los pedidos urgentes no se dividen"),
        ("KeepAllWhole", "Ningún pedido se divide"));

    public static IReadOnlyDictionary<string, string> IdMethods { get; } = Build(
        ("PrintedLabel", "Etiqueta impresa"),
        ("ContainerBarcode", "Código de barras del contenedor"),
        ("PositionColor", "Color de la posición"),
        ("PutToLight", "Luz en la posición"));

    public static IReadOnlyDictionary<string, string> Checks { get; } = Build(
        ("ScanEachUnit", "Escanear cada unidad"),
        ("CountUnits", "Contar las unidades"),
        ("WeighOrder", "Pesar el pedido"),
        ("PhotoOfOrder", "Tomar una foto del pedido"),
        ("SupervisorReview", "Revisión del supervisor"));

    public static IReadOnlyDictionary<string, string> PickingModes { get; } = Build(
        ("SingleOrder", "Un pedido a la vez"),
        ("BatchSortAfter", "Varios pedidos, clasificar después"),
        ("BatchSortOnCart", "Varios pedidos, clasificar en el carro"));

    public static IReadOnlyDictionary<string, string> Allocations { get; } = Build(
        ("Fefo", "Primero lo que vence primero (FEFO)"),
        ("Fifo", "Primero lo que entró primero (FIFO)"));

    public static IReadOnlyDictionary<string, string> FactSources { get; } = Build(
        ("OutboundOrders", "Pedidos de salida liberados a esta bodega en los últimos 90 días"),
        ("PickTasks", "Tareas de picking marcadas urgentes en los últimos 90 días"));

    private static ReadOnlyDictionary<string, string> Build(params (string Key, string Text)[] items) =>
        new(items.ToDictionary(item => item.Key, item => item.Text, StringComparer.Ordinal));
}
