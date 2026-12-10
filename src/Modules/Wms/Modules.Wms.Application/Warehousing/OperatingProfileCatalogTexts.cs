using System.Collections.ObjectModel;

namespace Modules.Wms.Application;

/// <summary>
/// Los textos de los catálogos del perfil operativo: una clave de <c>OperatingProfileCatalog</c>, su texto en español, el de la
/// maqueta del asistente (spec 2026-12-07 de los catálogos §2.4). Viven acá y no en la pantalla porque la tarjeta de frontend prohíbe
/// escribir un texto de regla, objetivo o modalidad allá. Cambiar un texto o agregar una clave no pide migración: las claves viven en
/// el <c>jsonb</c> de cada versión.
/// </summary>
public static class OperatingProfileCatalogTexts
{
    public static IReadOnlyDictionary<string, string> Goals { get; } = Build(
        ("MeetCutoffs", "Cumplir los horarios de despacho"),
        ("ShortenPickingTime", "Reducir el tiempo total de picking"),
        ("ShortenTravel", "Reducir la distancia recorrida"),
        ("MoreLinesPerHour", "Recoger más líneas por hora"),
        ("BalanceWorkload", "Equilibrar la carga entre operarios"),
        ("ShortenSortingTime", "Reducir el tiempo de clasificación"),
        ("ReduceAisleCongestion", "Reducir la congestión en los pasillos"));

    public static IReadOnlyDictionary<string, string> RuleGroups { get; } = Build(
        ("Combine", "Pedidos que no se combinan en un mismo grupo"),
        ("Carry", "Productos que no viajan juntos"),
        ("Priority", "Pedidos con prioridad especial"),
        ("Release", "Liberar un grupo incompleto cuando"),
        ("Lot", "Lote, vencimiento y manipulación"),
        ("Replan", "Interrumpir o replanificar una tarea cuando"));

    /// <summary>La nota bajo el título de un grupo; sólo la tienen los grupos que la maqueta anota.</summary>
    public static IReadOnlyDictionary<string, string> RuleGroupNotes { get; } = Build(
        ("Combine", "Incluye transportadora y destino."),
        ("Carry", "Usa las marcas del paso 3."));

    public static IReadOnlyDictionary<string, string> Rules { get; } = Build(
        ("NoMixWholesale", "Mayorista con otros tipos de pedido"),
        ("NoMixCarriers", "Pedidos de transportadoras distintas"),
        ("NoMixCutoffs", "Pedidos de cortes de despacho distintos"),
        ("NoMixLocalAndOutOfTown", "Pedidos de fuera de la ciudad con pedidos locales"),
        ("NoFragileWithBulky", "Frágiles con voluminosos"),
        ("SpecialHandlingAlone", "Manipulación especial con otros productos"),
        ("UrgentOrdersFirst", "Los urgentes van primero"),
        ("WholesaleAppointmentBeforeCutoff", "Mayorista con cita de entrega va antes de su corte"),
        ("ReleaseOnMaxWait", "Se cumple el tiempo máximo de espera"),
        ("ReleaseNearCutoff", "Falta poco para el corte de despacho"),
        ("ReleaseOnIdleOperator", "Hay un operario libre y pedidos esperando"),
        ("StrictFefo", "Respetar FEFO aunque alargue el recorrido"),
        ("OneLotPerProductPerOrder", "No mezclar lotes de un producto en un mismo pedido"),
        ("ReplanOnUrgentOrder", "Entra un pedido urgente"),
        ("ReplanOnShortLocation", "Una ubicación no tiene las unidades esperadas"),
        ("ReplanOnCancelledOrder", "Se cancela un pedido del grupo"));

    /// <summary>El texto corto de una regla, el que el resumen del perfil lista como restricción; sólo lo tienen algunas.</summary>
    public static IReadOnlyDictionary<string, string> RuleSummaries { get; } = Build(
        ("NoMixWholesale", "Mayorista no se mezcla con otros tipos"),
        ("NoMixCarriers", "Un grupo, una transportadora"),
        ("NoMixCutoffs", "Un grupo, un corte de despacho"),
        ("NoMixLocalAndOutOfTown", "Locales y de fuera de la ciudad van aparte"),
        ("NoFragileWithBulky", "Frágiles y voluminosos nunca juntos"),
        ("SpecialHandlingAlone", "Manipulación especial viaja aparte"),
        ("UrgentOrdersFirst", "Urgentes primero"),
        ("WholesaleAppointmentBeforeCutoff", "Mayorista con cita antes de su corte"),
        ("StrictFefo", "FEFO siempre, aunque alargue el recorrido"),
        ("OneLotPerProductPerOrder", "Un solo lote por producto en cada pedido"));

    public static IReadOnlyDictionary<string, string> SplitPolicies { get; } = Build(
        ("SplitAny", "Se pueden dividir"),
        ("KeepAllWhole", "Ninguno se divide"),
        ("KeepWholesaleWhole", "Sólo mayorista no se divide"));

    public static IReadOnlyDictionary<string, string> IdMethods { get; } = Build(
        ("PrintedLabel", "Etiqueta del pedido"),
        ("ContainerBarcode", "Placa del contenedor"),
        ("NumberedPosition", "Posición numerada"));

    public static IReadOnlyDictionary<string, string> Checks { get; } = Build(
        ("ScanEachUnit", "Leer cada unidad al clasificar"),
        ("CountUnits", "Confirmar las cantidades de cada pedido"),
        ("CheckLotAndExpiry", "Revisar lote y vencimiento"),
        ("OnlyCompleteOrders", "Pasar a empaque sólo pedidos completos"));

    public static IReadOnlyDictionary<string, string> PickingModes { get; } = Build(
        ("SingleOrder", "Pedido por pedido"),
        ("BatchSortAfter", "Agrupado, clasificando después"),
        ("BatchSortOnCart", "Agrupado, clasificando en el equipo"));

    public static IReadOnlyDictionary<string, string> Allocations { get; } = Build(
        ("Fifo", "FIFO: primero lo más antiguo"),
        ("NearestLocation", "Sin regla: la ubicación más cercana"));

    public static IReadOnlyDictionary<string, string> FactSources { get; } = Build(
        ("OutboundOrders", "Historial de pedidos · 90 días"),
        ("PickTasks", "Tareas de picking · 90 días"));

    public static IReadOnlyDictionary<string, string> SimulationModes { get; } = Build(
        ("BatchSortAfter", "Clasificando después"),
        ("BatchSortOnCart", "Clasificando en el equipo"));

    public static IReadOnlyDictionary<string, string> SimulationGroupings { get; } = Build(
        ("Proximity", "Cercanía de las ubicaciones"),
        ("Cutoff", "Corte de despacho"),
        ("SharedProducts", "Productos compartidos"));

    public static IReadOnlyDictionary<string, string> SimulationRoutes { get; } = Build(
        ("SShape", "En S por los pasillos"),
        ("Shortest", "Ruta más corta"));

    public static IReadOnlyDictionary<string, string> SimulationAssignments { get; } = Build(
        ("ByZone", "Por zona asignada"),
        ("Balanced", "Carga equilibrada"));

    public static IReadOnlyDictionary<string, string> SimulationDatasets { get; } = Build(
        ("Yesterday", "Ayer"),
        ("PeakDayOfMonth", "Día pico del mes"),
        ("Last7DaysAverage", "Promedio de los últimos 7 días"));

    public static IReadOnlyDictionary<string, string> DiagnosisGroups { get; } = Build(
        ("MissingInformation", "Información incompleta"),
        ("Inconsistency", "Inconsistencias"),
        ("InsufficientCapacity", "Capacidad insuficiente"),
        ("DataToValidate", "Datos por validar"),
        ("UnusableStrategy", "Estrategias que no se pueden usar"));

    private static ReadOnlyDictionary<string, string> Build(params (string Key, string Text)[] items) =>
        new(items.ToDictionary(item => item.Key, item => item.Text, StringComparer.Ordinal));
}
