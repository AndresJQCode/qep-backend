namespace Modules.Projects.Domain;

/// <summary>
/// Cuándo vence un hito por fecha (spec 2026-12-22, tarjeta 640). Pura: no lee reloj ni base. «Hoy» lo pone quien llama, y es el de la zona
/// de la empresa, nunca el de UTC ni el del servidor.
/// </summary>
public static class ProjectDateMilestone
{
    /// <summary>
    /// Verdadero si el disparador es <see cref="ProjectMilestoneTrigger.Date"/>, el hito tiene fecha y esa fecha es hoy o ya pasó. El «ya pasó»
    /// (<c>&lt;=</c>, no <c>==</c>) es lo que recupera un día en que el proceso estuvo apagado: igualar dejaría el hito sin cobrar para siempre.
    /// La fecha de un hito que no es por fecha no cuenta, aunque la traiga.
    /// </summary>
    public static bool IsDue(ProjectMilestoneTrigger trigger, DateOnly? date, DateOnly today) =>
        trigger == ProjectMilestoneTrigger.Date && date is { } due && due <= today;
}
