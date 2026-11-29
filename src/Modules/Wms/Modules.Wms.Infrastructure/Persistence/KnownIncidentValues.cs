using Modules.Wms.Domain.Control;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Los tipos y las resoluciones de novedad que este build sabe leer, como <see cref="KnownTaskValues"/> lo hace con las tareas. Un pod
/// más nuevo puede escribir un tipo de novedad que este no conoce (el corte siguiente se despliega encima del anterior): una fila
/// que no se puede materializar lanza, y la bandeja, el tablero y los conteos que verifican novedades responderían 500 durante el
/// despliegue (spec T3a §12 «Menores», que T4 cumple). Las consultas que leen novedades por lista o por conteo filtran por estos
/// valores. <b>No quites el filtro</b>: es lo que deja desplegar el tipo siguiente sin migrar en dos pasos. Se guardan como texto y
/// por nombre.
/// </summary>
internal static class KnownIncidentValues
{
    public static readonly IncidentType[] Types = Enum.GetValues<IncidentType>();

    public static readonly IncidentResolution[] Resolutions = Enum.GetValues<IncidentResolution>();

    public static readonly string[] TypeNames = Enum.GetNames<IncidentType>();

    public static readonly string[] ResolutionNames = Enum.GetNames<IncidentResolution>();
}
