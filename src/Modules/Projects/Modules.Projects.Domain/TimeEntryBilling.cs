namespace Modules.Projects.Domain;

/// <summary>El estado de cobro de un registro de tiempo (spec 2026-12-22, tarjeta 647). Se deriva al leer y nunca se guarda: viaja por nombre.</summary>
public enum TimeEntryState
{
    /// <summary>Facturable y sin un cobro vivo: nada lo reclama, o el cobro que lo reclamaba se anuló.</summary>
    Unbilled,

    /// <summary>Reclamado por un cobro en borrador: todavía se puede soltar.</summary>
    InDraft,

    /// <summary>Reclamado por un cobro confirmado, facturado o pagado: ya no se edita, no se borra ni se aparta.</summary>
    Billed,

    /// <summary>Apartado: no entra en ningún cobro.</summary>
    NonBillable,
}

/// <summary>
/// La regla del estado de cobro vive en tres sitios: la memoria (esta clase) y dos consultas de <c>TimeEntryRepository</c> (el filtro
/// <c>state</c> de <c>ListByProjectAsync</c> y <c>UnbilledRows</c>, la de las horas sin cobrar). Las dos de SQL no comparten el predicado porque
/// proyectan filas distintas (la lista lleva la historia y el cobro; la vista de sin cobrar, un registro plano) y EF no traduce un predicado
/// compuesto entre ambas sin reescribir expresiones. Las pruebas de integración recorren los cinco estados de <see cref="ProjectChargeStatus"/>
/// por los tres. Un valor nuevo de <see cref="ProjectChargeStatus"/> hay que decidirlo en los tres.
/// </summary>
public static class TimeEntryBilling
{
    /// <summary>Un registro no facturable es <c>NonBillable</c> pase lo que pase con el cobro; uno facturable depende del cobro que lo reclama
    /// (<c>null</c> si nadie lo reclama).</summary>
    public static TimeEntryState StateOf(bool billable, ProjectChargeStatus? chargeStatus)
    {
        if (!billable)
        {
            return TimeEntryState.NonBillable;
        }

        return chargeStatus switch
        {
            ProjectChargeStatus.Draft => TimeEntryState.InDraft,
            ProjectChargeStatus.Confirmed or ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid => TimeEntryState.Billed,
            _ => TimeEntryState.Unbilled,
        };
    }

    /// <summary>Los estados de cobro que ya no dejan tocar el registro, para el filtro de SQL.</summary>
    public static IReadOnlyList<ProjectChargeStatus> BilledStatuses { get; } =
        [ProjectChargeStatus.Confirmed, ProjectChargeStatus.Invoiced, ProjectChargeStatus.Paid];
}

/// <summary>
/// El valor de una hora de trabajo (spec 2026-12-22, tarjeta 647): <c>minutos × tarifa / 60</c> redondeado a dos decimales, alejándose de
/// cero, <b>por registro</b>. Un total suma valores ya redondeados: así la suma de la lista coincide con el total y con la futura línea del cobro.
/// </summary>
public static class HourValue
{
    public static decimal Of(int minutes, decimal hourlyRate) =>
        Math.Round(minutes * hourlyRate / 60m, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// La tarifa de cada persona en un proyecto (spec 2026-12-22, tarjeta 647): su rol en el equipo del proyecto, la tarifa de ese rol en la
/// <see cref="ProjectRateCard"/> y la regla de moneda. Función pura, para que el listado de horas del proyecto y la vista de horas sin cobrar
/// valoren igual.
/// <para><b>Moneda:</b> la tarifa de la configuración no guarda moneda; se entiende en la de la empresa. Si el proyecto está en otra moneda y
/// el rol no se cotizó, la hora no se valora (<c>null</c>) en vez de rotular pesos como dólares. La tarifa cotizada viaja en la moneda del
/// proyecto, porque sale de su cotización.</para>
/// </summary>
public sealed class ProjectMemberRates
{
    private readonly ProjectRateCard _card;
    private readonly IReadOnlyDictionary<Guid, Guid> _roleOfMember;
    private readonly string _projectCurrency;
    private readonly string _tenantCurrency;

    public ProjectMemberRates(
        ProjectRateCard card, IReadOnlyDictionary<Guid, Guid> roleOfMember, string projectCurrency, string tenantCurrency)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(roleOfMember);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectCurrency);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantCurrency);
        _card = card;
        _roleOfMember = roleOfMember;
        _projectCurrency = projectCurrency;
        _tenantCurrency = tenantCurrency;
    }

    /// <summary>La tarifa por hora de la persona en este proyecto, o <c>null</c> si no tiene rol, la configuración no conoce su rol o la tarifa
    /// no es comparable con la moneda del proyecto.</summary>
    public decimal? HourlyRateOf(Guid memberId)
    {
        if (!_roleOfMember.TryGetValue(memberId, out var roleId) || _card.Find(roleId) is not { } view)
        {
            return null;
        }

        var comparable = view.Source == ProjectRateSource.Quoted
            || string.Equals(_projectCurrency, _tenantCurrency, StringComparison.OrdinalIgnoreCase);
        return comparable ? view.HourlyRate : null;
    }

    /// <summary>El valor de <paramref name="minutes"/> de la persona (<see cref="HourValue.Of"/>), o <c>null</c> si no hay tarifa.</summary>
    public decimal? ValueOf(Guid memberId, int minutes) =>
        HourlyRateOf(memberId) is { } rate ? HourValue.Of(minutes, rate) : null;
}
