namespace Modules.Wms.Application;

/// <summary>Los textos de los avisos del plano (spec 2026-12-07 §2.3). Cada explicación afirma sólo lo que el código hace.</summary>
internal static class OperatingProfileLayoutTexts
{
    public static string Text(OperatingProfileLayoutPendingKey key, int count) => key switch
    {
        OperatingProfileLayoutPendingKey.NoLayout => "La bodega no tiene plano",
        OperatingProfileLayoutPendingKey.NoLocationsInLayout => "Ninguna ubicación está en el plano",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    public static string Detail(OperatingProfileLayoutPendingKey key) => key switch
    {
        OperatingProfileLayoutPendingKey.NoLayout =>
            "Dibújala en el editor de bodega. Sin plano, QEP no puede calcular recorridos ni capacidades.",
        OperatingProfileLayoutPendingKey.NoLocationsInLayout =>
            "Ata las zonas, estanterías o muelles del plano a sus ubicaciones en el editor de bodega. "
            + "Sin eso, QEP no puede calcular recorridos ni capacidades.",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };
}
