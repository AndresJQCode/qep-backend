namespace Modules.Wms.Application;

/// <summary>
/// La sección <c>Wms:Shifts</c> de appsettings. Spec 2026-12-01 §5.4 (D-7): <see cref="AutoCloseEnabled"/> prende el cierre automático de los
/// turnos vencidos. <b>Apagado por defecto</b> a propósito, como <see cref="WmsAvailabilityOptions.NextRequiresAvailable"/>: con la app vieja,
/// que no sabe de turnos, un cierre automático dejaría al operario «Disponible» en pantalla y <c>OffShift</c> en el servidor. Se prende cuando
/// la app de Android 5/5 esté en todos los celulares. Apagado, los turnos se abren, se ven y se cierran a mano; sólo no se cierran solos. Es
/// del despliegue y no del tenant.
/// </summary>
public sealed class WmsShiftOptions
{
    public const string SectionName = "Wms:Shifts";

    public bool AutoCloseEnabled { get; init; }
}
