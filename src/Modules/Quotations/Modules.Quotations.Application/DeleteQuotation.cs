using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary><paramref name="ExpectedVersion"/> es el <c>If-Match</c>: el <c>Quotation.Version</c> que la pantalla cargó.</summary>
public sealed record DeleteQuotationCommand(Guid TenantId, Guid QuotationId, long ExpectedVersion) : ICommand<bool>;

/// <summary>
/// Elimina una cotización que nunca salió del borrador (tarjeta 604, spec 2026-12-22): borrado lógico, auditoría atómica y
/// <c>quotations.quotation.deleted.v1</c> para que Pipeline quite el vínculo, todo en un solo guardado.
///
/// El orden de las guardas es el de <see cref="SaveQuotationHandler"/>: permiso, cotización, módulo de proyectos, el 409 y por
/// último la versión. El 409 va antes del 412: a quien tiene la pantalla vieja le sirve más saber que ya se envió.
///
/// No llama <c>ProjectQuotationGuard.EnsureNotProject</c> (spec D-3): el contrato pide 409 para una cotización con plan de proyecto
/// y la guarda da 422. <see cref="Quotation.CanBeDeleted"/> ya la deja fuera, y el 409 no lleva ningún dato de la cotización.
/// </summary>
public sealed class DeleteQuotationHandler(
    IQuotationRepository repository,
    IOrderRepository orders,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditRecorder auditRecorder,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IMembershipDirectory membershipDirectory,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IClock clock)
    : ICommandHandler<DeleteQuotationCommand, bool>
{
    public const string AuditAction = "quotation.quotation.deleted";

    // El contrato pide el prefijo `quotations.` y no el `quotation.` del resto de los códigos del módulo (spec D-1).
    public const string NotDeletableCode = "quotations.quotation.not_deletable";

    public async Task<bool> HandleAsync(DeleteQuotationCommand command, CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, QuotationsPermissions.QuotationManage);

        var quotation = await repository.FindAsync(
            command.TenantId, new QuotationId(command.QuotationId), cancellationToken)
            ?? throw QuotationNotFound.For(command.QuotationId);
        await ProjectModuleGuard.EnsureAsync(
            tenantModules, command.TenantId, quotation.Kind, cancellationToken);

        // El pedido derivado no lo ve el agregado: vive en el mismo módulo y se pregunta aquí.
        if (!quotation.CanBeDeleted
            || await orders.FindByQuotationIdAsync(command.TenantId, quotation.Id, cancellationToken) is not null)
        {
            throw new ResourceConflictException(
                NotDeletableCode,
                "Only a draft that was never sent, has no order and has no project plan can be deleted.");
        }

        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The quotation changed after it was loaded.");
        }

        var deletedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        quotation.Delete(deletedBy, now);
        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, AuditAction, quotation.Id.ToString(), now);
        lifecycleEvents.PublishDeleted(quotation, now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
