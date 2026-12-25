namespace Modules.Projects.Domain;

/// <summary>
/// Hasta qué nivel de consumo de horas se avisó en un proyecto (tarjeta 790). Vive fuera del agregado <see cref="Project"/>, como
/// <see cref="ProjectAdvanceWaiver"/>: escribirlo no sube la versión del proyecto, o quien registra tiempo chocaría con quien mueve historias.
/// Hay a lo sumo una fila por proyecto; sin fila es <see cref="HoursStatus.OnTrack"/> sin avisos.
/// </summary>
public sealed class ProjectHoursNotice
{
    private ProjectHoursNotice()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>El nivel que se vio la última vez.</summary>
    public HoursStatus Level { get; private set; }

    /// <summary>Cuántos avisos han salido: distingue un cruce del siguiente en la clave de la campana.</summary>
    public int Sent { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ProjectHoursNotice Start(Guid tenantId, Guid projectId, DateTimeOffset now) =>
        new() { TenantId = tenantId, ProjectId = projectId, Level = HoursStatus.OnTrack, UpdatedAt = now };

    /// <summary>Deja el nivel en <paramref name="current"/> y devuelve <c>true</c>, contando el aviso, sólo si subió: bajar no es cruzar, y
    /// volver a subir sí. Con el mismo nivel no toca nada.</summary>
    public bool Observe(HoursStatus current, DateTimeOffset now)
    {
        if (current == Level)
        {
            return false;
        }

        var crossed = current > Level;
        Level = current;
        UpdatedAt = now;
        if (crossed)
        {
            Sent++;
        }

        return crossed;
    }
}
