namespace Modules.Quotations.Application;

/// <summary>
/// Los eventos que la cotización de proyecto con plan escribe en el outbox (spec 2026-12-15 §2). Públicos porque la prueba de paridad
/// de Bootstrapper compara el nombre con la copia que lee Notifications: ningún módulo referencia al otro, y un nombre que cambia en
/// un solo lado deja al líder sin aviso y sin error.
/// </summary>
public static class ProjectQuotationEventNames
{
    /// <summary>«Pasar a precio»: el estimador entregó el alcance al líder. Lo leen la campanita del líder (Notifications) y Soporte,
    /// que resuelve la tarea de estimación; su payload suma <c>estimationTaskId</c> (nulo sin tarea).</summary>
    public const string ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1";

    /// <summary>El primer guardado con horas después de asignar la tarea de estimación: Soporte la pone en curso. Payload
    /// <c>{ tenantId, quotationId, estimationTaskId, version, occurredAt }</c>.</summary>
    public const string EstimationStarted = "quotations.project-quotation.estimation-started.v1";

    /// <summary>El líder devolvió la cotización a estimación: Soporte reabre la tarea de estimación resuelta. Mismo payload que
    /// <see cref="EstimationStarted"/>; sólo sale si la cotización tiene tarea de estimación.</summary>
    public const string ReturnedToEstimation = "quotations.project-quotation.returned-to-estimation.v1";

    /// <summary>El líder registró que el cliente aprobó la cotización de proyecto (spec 2026-12-15 de aprobación). Mismo payload que
    /// <c>quotations.quotation.sent.v1</c> (<c>tenantId</c>, <c>quotationId</c>, <c>quotationNumber</c>, <c>clientId</c>,
    /// <c>advisorMemberId</c>, <c>total</c>, <c>currency</c>, <c>occurredAt</c>), con el <c>total</c> del documento aprobado: Pipeline
    /// lo lee con el mismo lector y gana el negocio sin pedido.</summary>
    public const string Approved = "quotations.project-quotation.approved.v1";

    /// <summary>El cliente pidió cambios o rechazó desde el enlace (spec 792). Payload <c>{ tenantId, quotationId, quotationNumber, name,
    /// leadMemberId, answer, version, occurredAt }</c>, sin el texto: la pantalla lo lee en la cotización.</summary>
    public const string ClientResponded = "quotations.project-quotation.client-responded.v1";

    /// <summary>El cliente no ha respondido en el plazo (spec 796). Payload <c>{ tenantId, quotationId, quotationNumber, name,
    /// leadMemberId, linkId, sentAt, occurredAt }</c>. <c>linkId</c> es la fila del envío y no abre nada: el token no sale.</summary>
    public const string AwaitingReply = "quotations.project-quotation.awaiting-reply.v1";

    /// <summary>La cotización enviada está por vencer sin aprobar (spec 796). Como <see cref="AwaitingReply"/>, con
    /// <c>validUntil</c> en vez de <c>sentAt</c>.</summary>
    public const string Expiring = "quotations.project-quotation.expiring.v1";
}
