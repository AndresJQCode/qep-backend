namespace Modules.Wms.Application;

// Spec 2026-12-07 (resumen del plano en el perfil operativo). Backend for frontend: el paso 1 del asistente dibuja «Lo que QEP leyó del
// plano» y «Lo que falta o conviene revisar» sin contar nada en el navegador.

/// <summary>
/// El resumen del plano de la bodega. Nunca es <c>null</c>, ni siquiera sin plano (ceros, <c>building</c> nulo y el aviso
/// <c>NoLayout</c>): la pantalla no ramifica y guardar y activar la repintan con la misma forma.
/// <para>
/// <c>Version</c> es la del plano de hoy (0 sin plano) y <c>ChangedSinceActive</c> dice si se modificó después de guardar la versión
/// activa del perfil: la pantalla escribe «desde la versión N» con <c>active.number</c>. No viaja la versión del plano con que se guardó,
/// porque nada la guarda; los dos sellos de tiempo ya responden la pregunta.
/// </para>
/// <para>
/// No hay conexiones entre pasillos ni sentido de circulación: el plano no los guarda y un campo siempre nulo no se puede corregir en
/// ningún lado. Las ubicaciones se reparten por <c>LocationRole</c>, que es lo que guarda cada una; el modelo no tiene los tipos
/// «Estante», «Palé» o «Piso».
/// </para>
/// </summary>
public sealed record OperatingProfileLayoutDto(
    string Status,
    long Version,
    bool ChangedSinceActive,
    LayoutBuildingDto? Building,
    int Zones,
    int Aisles,
    int Racks,
    int Docks,
    int Stations,
    int? MaxLevels,
    int Locations,
    IReadOnlyList<OperatingProfileLayoutRoleCountDto> LocationsByRole,
    IReadOnlyList<OperatingProfileLayoutPendingDto> Pending);

/// <summary>Cuántas ubicaciones del plano hay con ese rol. Viajan todos los roles, también en cero, para que la pantalla no tenga que
/// conocer el enum para dibujar el que falta.</summary>
public sealed record OperatingProfileLayoutRoleCountDto(string Role, int Count);

/// <summary>Un aviso de «Lo que falta o conviene revisar», con su título, su explicación y la severidad que le da el color: la pantalla
/// no decide severidades ni escribe textos.</summary>
public sealed record OperatingProfileLayoutPendingDto(string Key, string Severity, string Text, string Detail);
