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
/// La regla del estado de cobro vive en cuatro sitios: la memoria (esta clase) y tres consultas de <c>TimeEntryRepository</c> (el filtro
/// <c>state</c> de <c>ListByProjectAsync</c>, <c>UnbilledRows</c>, la de las horas sin cobrar, y <c>ListClaimableAsync</c>, la del borrador de
/// cobro). Las de SQL no comparten el predicado porque
/// proyectan filas distintas (la lista lleva la historia y el cobro; la vista de sin cobrar, un registro plano) y EF no traduce un predicado
/// compuesto entre ambas sin reescribir expresiones. Las pruebas de integración recorren los cinco estados de <see cref="ProjectChargeStatus"/>
/// por los cuatro. Un valor nuevo de <see cref="ProjectChargeStatus"/> hay que decidirlo en los cuatro.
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

/// <summary>El rol de una persona en un proyecto, tal como se valora.</summary>
public sealed record ProjectMemberRole(Guid RoleId, string Name, decimal? HourlyRate, ProjectRateSource Source);

/// <summary>
/// La tarifa de cada persona en un proyecto (spec 2026-12-22, tarjeta 647): su rol en el equipo del proyecto, la tarifa de ese rol en la
/// <see cref="ProjectRateCard"/>. Función pura, para que el listado de horas del proyecto y la vista de horas sin cobrar valoren igual.
/// <para><b>Moneda:</b> la regla vive sólo en <see cref="ProjectRateCard"/> (tarjeta 713): la tarifa que da ya es la de la moneda del proyecto, o
/// <c>null</c> si el rol no se cotizó y la configuración no tiene tarifa en esa moneda; entonces la hora no se valora, en vez de rotular pesos
/// como dólares.</para>
/// </summary>
public sealed class ProjectMemberRates
{
    private readonly ProjectRateCard _card;
    private readonly IReadOnlyDictionary<Guid, Guid> _roleOfMember;

    public ProjectMemberRates(ProjectRateCard card, IReadOnlyDictionary<Guid, Guid> roleOfMember)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(roleOfMember);
        _card = card;
        _roleOfMember = roleOfMember;
    }

    /// <summary>La tarifa por hora de la persona en este proyecto, o <c>null</c> si no tiene rol, la configuración no conoce su rol o el rol no tiene
    /// tarifa en la moneda del proyecto.</summary>
    public decimal? HourlyRateOf(Guid memberId) => RoleOf(memberId)?.HourlyRate;

    /// <summary>El rol de la persona en este proyecto con su nombre, tarifa y origen (tarjeta 650), o <c>null</c> si no tiene rol o la
    /// configuración ya no lo conoce. La tarifa puede ser <c>null</c> (sin tarifa en la moneda del proyecto).</summary>
    public ProjectMemberRole? RoleOf(Guid memberId) =>
        _roleOfMember.TryGetValue(memberId, out var roleId) && _card.Find(roleId) is { } view
            ? new ProjectMemberRole(roleId, view.Name, view.HourlyRate, view.Source)
            : null;

    /// <summary>El valor de <paramref name="minutes"/> de la persona (<see cref="HourValue.Of"/>), o <c>null</c> si no hay tarifa.</summary>
    public decimal? ValueOf(Guid memberId, int minutes) =>
        HourlyRateOf(memberId) is { } rate ? HourValue.Of(minutes, rate) : null;
}
