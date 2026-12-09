using BuildingBlocks.Application;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public sealed record RetryTenantDeletionCommand(TenantId TenantId, TenantId TargetTenantId) : ICommand<OperatorTenantDetailDto>;

/// <summary>Spec 2026-12-08: vuelve a poner en <c>Running</c> una eliminación que agotó sus intentos. Con una que ya corre no
/// cambia nada (doble clic); sin ninguna abierta es 404, porque lo real es que ya terminó y la empresa no existe.</summary>
public sealed class RetryTenantDeletionHandler(
    ITenantDeletionRepository deletions,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IOperatorTenantReader reader,
    IClock clock)
    : ICommandHandler<RetryTenantDeletionCommand, OperatorTenantDetailDto>
{
    public async Task<OperatorTenantDetailDto> HandleAsync(
        RetryTenantDeletionCommand command, CancellationToken cancellationToken)
    {
        OperatorAuthorization.EnsureAuthorized(executionContext, command.TenantId, OperatorPermissions.TenantsDelete, operatorTenant);

        var deletion = await deletions.FindOpenAsync(command.TargetTenantId, cancellationToken)
            ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");
        if (deletion.Status == TenantDeletionStatus.Failed)
        {
            deletion.Retry();
            auditRecorder.Record(
                command.TargetTenantId.Value,
                executionContext.SubjectId,
                "tenancy.tenant.deletion_retried",
                "tenant",
                command.TargetTenantId.Value.ToString(),
                "success",
                [$"slug:{deletion.Slug}"],
                clock.UtcNow);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }
}
