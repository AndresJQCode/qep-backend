namespace Modules.Wms.Application;

/// <summary>
/// La sección <c>Wms:Availability</c> de appsettings. Spec 2026-11-30 D-8 (R5): <see cref="NextRequiresAvailable"/> hace que «Siguiente
/// tarea» exija estar <c>Available</c> (422 <c>wms.availability.not_available</c>). <b>Apagado por defecto</b> a propósito: el spec pide
/// prenderlo sólo después de desplegar la app con Android 1/5 (la que inicia turno); antes, un celular con la versión vieja no tiene cómo
/// ponerse disponible y se quedaría sin trabajo. Es del despliegue y no del tenant: lo prende el owner cuando la app nueva está en todos los
/// celulares.
/// </summary>
public sealed class WmsAvailabilityOptions
{
    public const string SectionName = "Wms:Availability";

    public bool NextRequiresAvailable { get; init; }
}
