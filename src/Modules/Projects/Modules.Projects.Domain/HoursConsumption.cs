namespace Modules.Projects.Domain;

/// <summary>Cómo va el consumo de horas contra lo estimado. El orden es el de gravedad y se compara. Viaja por nombre.</summary>
public enum HoursStatus
{
    OnTrack,
    AtRisk,
    Over,
}

/// <summary>Consumo de horas (tarjeta 790): los minutos registrados dentro del alcance contra los estimados en la cotización
/// (<c>null</c> sin cotización). Es el único sitio de la regla de los umbrales.</summary>
public sealed record HoursConsumption(int LoggedMinutes, int? EstimatedMinutes)
{
    /// <summary><c>Over</c> por encima del 100 %, <c>AtRisk</c> desde el 75 % y <c>OnTrack</c> por debajo; <c>null</c> sin estimado. Se
    /// compara en enteros largos, sin porcentaje redondeado. Con estimado 0, cualquier minuto pasa (como
    /// <see cref="ProjectStory.IsOverEstimate"/>) y sin minutos no hay riesgo.</summary>
    public HoursStatus? Status
    {
        get
        {
            if (EstimatedMinutes is not { } estimated)
            {
                return null;
            }

            if (LoggedMinutes > estimated)
            {
                return HoursStatus.Over;
            }

            return estimated > 0 && LoggedMinutes * 100L >= estimated * 75L ? HoursStatus.AtRisk : HoursStatus.OnTrack;
        }
    }
}
