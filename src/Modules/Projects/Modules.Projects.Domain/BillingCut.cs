namespace Modules.Projects.Domain;

/// <summary>
/// La fecha del próximo corte de un proyecto por lo ejecutado (spec 2026-12-22, D-3 y D-4). Función pura. Hoy no hay día de corte guardado:
/// el día de corte que viaja en la respuesta (<c>cutDay</c>) siempre es <c>null</c>, que significa «último día del mes»; por eso esta función no lo recibe.
/// </summary>
public static class BillingCut
{
    /// <summary>El último día del mes de <paramref name="today"/>. Si hoy ya es ese día, el corte es hoy.</summary>
    public static DateOnly NextOn(DateOnly today) =>
        new(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
}
