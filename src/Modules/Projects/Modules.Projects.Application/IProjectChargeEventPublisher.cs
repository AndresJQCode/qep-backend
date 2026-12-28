namespace Modules.Projects.Application;

/// <summary>
/// Los eventos que nacen de un cobro, en el outbox de plataforma y en el mismo <c>SaveChanges</c> que el cobro (spec 2026-12-22, tarjeta 640).
/// Calco de <c>IPurchaseOrderEventPublisher</c>: el adaptador sólo agrega el mensaje al contexto del módulo y la unidad de trabajo del escritor
/// lo confirma junto con el cobro y su auditoría, o ninguno.
/// </summary>
public interface IProjectChargeEventPublisher
{
    /// <summary>
    /// <see cref="ProjectsEventNames.MilestoneDue"/>: un hito quedó cobrable sin que alguien lo marcara. <paramref name="dueOn"/> es la fecha
    /// del hito (no el día en que corrió el proceso) o, en una entrega de fase (tarjeta 802), la fecha de aceptación, o, al cerrar (tarjeta 804), la de cierre. <c>correlation_id</c> es el id del cobro. No lleva montos ni destinatarios: quién avisa a quién lo decide el
    /// consumidor.
    /// </summary>
    void PublishMilestoneDue(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid milestoneId,
        string milestoneName,
        Guid chargeId,
        DateOnly dueOn,
        DateTimeOffset occurredAt);

    /// <summary>
    /// <see cref="ProjectsEventNames.CutReady"/>: el borrador del corte mensual está listo (tarjeta 653). <paramref name="cutOn"/> es el día del
    /// corte. <c>correlation_id</c> es el id del cobro. No lleva montos ni destinatarios.
    /// </summary>
    void PublishCutReady(
        Guid tenantId, Guid projectId, string projectName, Guid chargeId, DateOnly cutOn, DateTimeOffset occurredAt);
}
