using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Lo que hace en Quotations la reasignación de una tarea de estimación en Soporte (spec 2026-12-15, CA-3, D-9): el nuevo responsable
/// pasa a ser el estimador de la cotización que la tiene como tarea de estimación. <b>No usa el payload del evento para saber quién es:</b>
/// relee el responsable vigente en Soporte (<see cref="IProjectQuotationTasks.FindAssigneeAsync"/>), así que dos reasignaciones que llegan
/// fuera de orden terminan en el responsable de ahora. Una tarea que no es la de estimación de ninguna cotización, o que ya no tiene
/// responsable, no cambia nada. No guarda: guarda el procesador, que marca el mensaje procesado en el mismo guardado.
/// </summary>
public sealed class ProjectEstimationTaskReassignedApplier(
    IQuotationRepository repository, IProjectQuotationTasks tasks, IQuotationAuditPublisher auditPublisher)
{
    /// <summary><c>true</c> si el estimador cambió (la cotización quedó modificada y auditada).</summary>
    public async Task<bool> ApplyAsync(Guid tenantId, Guid taskId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var quotation = await repository.FindByEstimationTaskAsync(tenantId, taskId, cancellationToken);
        if (quotation is null)
        {
            return false;
        }

        if (await tasks.FindAssigneeAsync(tenantId, taskId, cancellationToken) is not { } assigneeId)
        {
            return false;
        }

        if (!quotation.ReassignEstimator(new MemberId(assigneeId), now))
        {
            return false;
        }

        // Lo hizo el sistema por el nuevo estimador: es a quien se le atribuye, como en el dominio.
        auditPublisher.Publish(
            tenantId, assigneeId, "quotation.project.estimator_reassigned", quotation.Id.ToString(), "success", now);
        return true;
    }
}
