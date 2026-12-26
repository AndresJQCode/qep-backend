namespace Modules.Projects.Domain;

public enum SupportTermStatus
{
    NotStarted,
    Active,
    Ended,
}

/// <summary>
/// El plazo de soporte (tarjeta 806): los días cotizados de soporte, contados desde el cierre, de calendario. No se guarda: se calcula al leer con
/// los días y la fecha de cierre. Pura: no lee reloj ni base; «hoy» lo pone quien llama, y es el de la zona de la empresa.
/// </summary>
public sealed record SupportTerm
{
    /// <summary>Con cuántos días de anticipación se avisa que el plazo está por vencer.</summary>
    public const int NoticeDays = 7;

    private SupportTerm(int days, DateOnly? endsOn) => (Days, EndsOn) = (days, endsOn);

    public int Days { get; }

    /// <summary>El último día con soporte; <c>null</c> mientras el proyecto no esté cerrado.</summary>
    public DateOnly? EndsOn { get; }

    /// <summary><c>null</c> sin días cotizados o en un proyecto cancelado.</summary>
    public static SupportTerm? Of(int days, ProjectStatus status, DateOnly? closedOn) =>
        days <= 0 || status == ProjectStatus.Cancelled ? null : new SupportTerm(days, closedOn?.AddDays(days));

    public SupportTermStatus StatusOn(DateOnly today)
    {
        if (EndsOn is not { } endsOn)
        {
            return SupportTermStatus.NotStarted;
        }

        // El último día todavía está activo.
        return today <= endsOn ? SupportTermStatus.Active : SupportTermStatus.Ended;
    }

    /// <summary>Cierto sólo si está activo y faltan <see cref="NoticeDays"/> días o menos.</summary>
    public bool IsEndingOn(DateOnly today) =>
        // Por número de día y no restando días a la fecha: con un cierre absurdamente viejo, restar lanzaría y tumbaría el cierre.
        EndsOn is { } endsOn && StatusOn(today) == SupportTermStatus.Active && endsOn.DayNumber - today.DayNumber <= NoticeDays;
}
