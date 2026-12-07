using System.Globalization;

namespace Modules.Wms.Application;

/// <summary>Los textos de los avisos del plano (spec 2026-12-07 §2.3). Cada explicación afirma sólo lo que el código hace.</summary>
internal static class OperatingProfileLayoutTexts
{
    // La cultura va explícita: «2.199» no puede depender de la configuración regional del servidor.
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-CO");

    public static string Text(OperatingProfileLayoutPendingKey key, int count) => key switch
    {
        OperatingProfileLayoutPendingKey.NoLayout => "La bodega no tiene plano",
        OperatingProfileLayoutPendingKey.NoLocationsInLayout => "Ninguna ubicación está en el plano",
        OperatingProfileLayoutPendingKey.LocationsOutsideLayout =>
            Counted(count, "ubicación fuera del plano", "ubicaciones fuera del plano"),
        OperatingProfileLayoutPendingKey.UnlinkedRacks => Counted(count, "estantería sin ubicación", "estanterías sin ubicación"),
        OperatingProfileLayoutPendingKey.BlockedLocations => Counted(count, "ubicación bloqueada", "ubicaciones bloqueadas"),
        OperatingProfileLayoutPendingKey.NoPackingStation => "No hay estación de empaque en el plano",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    public static string Detail(OperatingProfileLayoutPendingKey key) => key switch
    {
        OperatingProfileLayoutPendingKey.NoLayout =>
            "Dibújala en el editor de bodega. Sin plano, QEP no puede calcular recorridos ni capacidades.",
        OperatingProfileLayoutPendingKey.NoLocationsInLayout =>
            "Ata las zonas, estanterías o muelles del plano a sus ubicaciones en el editor de bodega. "
            + "Sin eso, QEP no puede calcular recorridos ni capacidades.",
        OperatingProfileLayoutPendingKey.LocationsOutsideLayout =>
            "No cuelgan de ningún elemento del plano: QEP no las tiene en cuenta para calcular recorridos.",
        OperatingProfileLayoutPendingKey.UnlinkedRacks =>
            "Están dibujadas en el plano pero no atadas a una ubicación del WMS: QEP no sabe qué guardan.",
        OperatingProfileLayoutPendingKey.BlockedLocations =>
            "Están bloqueadas en el WMS: el diagnóstico no las cuenta para picking.",
        OperatingProfileLayoutPendingKey.NoPackingStation =>
            "Los recorridos empiezan y terminan en un muelle del plano o, si no hay, en la esquina del edificio.",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    private static string Counted(int count, string singular, string plural) =>
        $"{count.ToString("N0", Spanish)} {(count == 1 ? singular : plural)}";
}
