namespace Modules.Wms.Domain.Shifts;

/// <summary>Spec 2026-12-01 §4.1: cómo se fijó el fin de un turno. Viaja y se guarda por nombre.</summary>
public enum ShiftEndKind
{
    /// <summary>El fin de una ocurrencia del horario de la bodega; el cierre suma la tolerancia del tenant.</summary>
    Schedule,

    /// <summary>Inicio fuera de horario o bodega sin turnos: termina al cumplir la duración máxima del tenant, sin tolerancia encima.</summary>
    MaxDuration,
}

/// <summary>Spec 2026-12-01 §4.5 (D-4): el cierre y el aviso previo, iguales para el servidor y para la app.</summary>
public static class ShiftClosePolicy
{
    /// <summary>El aviso «Tu turno termina en 15 min» suena 15 minutos antes del cierre real (D-4).</summary>
    public static readonly TimeSpan Warning = TimeSpan.FromMinutes(15);

    /// <summary>Cuánto extiende un toque de «Seguir trabajando» (D-1): 60 minutos fijos, sin tope de extensiones.</summary>
    public const int ExtensionMinutes = 60;

    /// <summary><c>endsAt + tolerancia</c> si el turno es del horario; <c>endsAt</c> si es por duración máxima (decisión 6: «al cumplirse»).</summary>
    public static DateTimeOffset ClosesAt(DateTimeOffset endsAt, ShiftEndKind kind, int graceMinutes) =>
        kind == ShiftEndKind.Schedule ? endsAt.AddMinutes(graceMinutes) : endsAt;

    public static DateTimeOffset WarnAt(DateTimeOffset closesAt) => closesAt - Warning;
}
