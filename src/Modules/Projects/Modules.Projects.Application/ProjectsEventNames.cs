namespace Modules.Projects.Application;

/// <summary>
/// Los eventos que Proyectos escribe en el outbox (spec 2026-12-20, rebanada 8). Públicos porque la prueba de paridad de Bootstrapper
/// compara el nombre con la copia que lee Notifications: ningún módulo referencia al otro, y un nombre que cambia en un solo lado deja al
/// dueño sin aviso y sin error.
/// </summary>
public static class ProjectsEventNames
{
    /// <summary>Un cronómetro llegó a 8 horas corriendo: la campana de su dueño lo avisa una sola vez, sin detenerlo. Payload
    /// <c>{ tenantId, timerId, memberId, projectId, storyId, storyKey, startedAt, occurredAt }</c>; <c>memberId</c> es la membresía del dueño
    /// y <c>storyKey</c> la clave «HU-n». Sin título de la historia ni nombre del proyecto.</summary>
    public const string TimerRunningLong = "projects.timer.running-long.v1";

    /// <summary>Un hito de un proyecto quedó cobrable sin que alguien lo marcara: el proceso de los hitos por fecha creó su cobro (tarjeta 640),
    /// o la entrega de una fase (tarjeta 802) o el cierre del proyecto (tarjeta 804) el de su hito. Payload
    /// <c>{ tenantId, projectId, projectName, milestoneId, milestoneName, chargeId, dueOn, occurredAt }</c>; <c>dueOn</c> es la fecha del hito
    /// (<c>yyyy-MM-dd</c>), no el día en que corrió el proceso, o la fecha de aceptación en una entrega o la de cierre, y <c>correlation_id</c> es el id del cobro. Lleva los nombres porque el aviso debe
    /// nombrar el proyecto y el hito y Notifications no referencia Projects. Sin montos ni destinatarios: quién tiene
    /// <c>projects.billing.manage</c> lo resuelve quien consume el evento.</summary>
    public const string MilestoneDue = "projects.milestone.due.v1";

    /// <summary>El borrador del corte mensual de un proyecto quedó listo (tarjeta 653). Payload
    /// <c>{ tenantId, projectId, projectName, chargeId, cutOn, occurredAt }</c>; <c>cutOn</c> es el día del corte (<c>yyyy-MM-dd</c>), igual al
    /// final del período del borrador, y <c>correlation_id</c> es el id del cobro. Sin montos ni destinatarios.</summary>
    public const string CutReady = "projects.billing-cut.ready.v1";

    /// <summary>El consumo de horas de un proyecto cruzó un umbral (tarjeta 790). Payload
    /// <c>{ tenantId, projectId, projectName, responsibleMemberId, status, loggedMinutes, estimatedMinutes, notice, occurredAt }</c>;
    /// <c>status</c> es <c>AtRisk</c> u <c>Over</c>, <c>notice</c> cuenta los avisos del proyecto y distingue un cruce del siguiente, y
    /// <c>correlation_id</c> es el id del proyecto. Sin dinero.</summary>
    public const string HoursThresholdReached = "projects.hours.threshold-reached.v1";

    /// <summary>El plazo de soporte de un proyecto cerrado está por vencer (tarjeta 806); sale una vez por cierre. Payload
    /// <c>{ tenantId, projectId, projectName, responsibleMemberId, closingId, endsOn, occurredAt }</c>; <c>closingId</c> es la fila <c>Closed</c>
    /// del historial de estados, <c>endsOn</c> el último día con soporte (<c>yyyy-MM-dd</c>) y <c>correlation_id</c> el id del proyecto. Sin
    /// dinero.</summary>
    public const string SupportEnding = "projects.support.ending.v1";
}
