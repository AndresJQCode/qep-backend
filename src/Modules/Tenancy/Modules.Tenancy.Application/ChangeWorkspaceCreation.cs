using BuildingBlocks.Application;
using FluentValidation;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-02 § 4.3: el operador permite o no que los miembros de un tenant creen workspaces. Mismo molde que
/// <see cref="ChangeTenantProviderCommand"/>. Texto a propósito: se valida antes de convertir.</summary>
public sealed record ChangeWorkspaceCreationCommand(
    TenantId TenantId,
    TenantId TargetTenantId,
    string? Status,
    string? Reason,
    string? Note) : ICommand<OperatorTenantDetailDto>;

public sealed class ChangeWorkspaceCreationValidator : AbstractValidator<ChangeWorkspaceCreationCommand>
{
    public ChangeWorkspaceCreationValidator()
    {
        RuleFor(command => command.Status).Must(OperatorInput.IsDirection).WithMessage("Status must be 'active' or 'inactive'.");
        RuleFor(command => command.Reason).Must(OperatorInput.IsReason).WithMessage("Unknown reason.");
        RuleFor(command => command.Note).MaximumLength(TenantChange.NoteMaxLength);
    }
}

public sealed class ChangeWorkspaceCreationHandler(
    ITenantWorkspaceCreation workspaceCreation,
    ITenantChangeRepository changeRepository,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IOperatorTenantReader reader,
    IClock clock,
    IValidator<ChangeWorkspaceCreationCommand> validator,
    ITenantDeletionRepository deletions)
    : ICommandHandler<ChangeWorkspaceCreationCommand, OperatorTenantDetailDto>
{
    public async Task<OperatorTenantDetailDto> HandleAsync(
        ChangeWorkspaceCreationCommand command, CancellationToken cancellationToken)
    {
        // operator.modules.manage, como los proveedores: mismo rol y misma consola.
        OperatorAuthorization.EnsureAuthorized(executionContext, command.TenantId, OperatorPermissions.ModulesManage, operatorTenant);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // El candado de toda operación de la consola sobre el tenant, antes de leer nada.
        await using (var scope = await unitOfWork.BeginTenantChangeScopeAsync(command.TargetTenantId, cancellationToken))
        {
            // Dentro del candado: RequestTenantDeletion toma este mismo candado, así que ninguna eliminación se cuela
            // entre este chequeo y el commit.
            await TenantDeletionGuard.EnsureNotDeletingAsync(deletions, command.TargetTenantId, cancellationToken);
            var current = await workspaceCreation.FindAsync(command.TargetTenantId, cancellationToken)
                ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");

            // El validador ya garantizó que el texto es conocido: estas conversiones no lanzan.
            var to = TenantChangeVocabulary.ParseModuleStatus(command.Status!);
            var reason = TenantChangeVocabulary.ParseReason(command.Reason!);
            var from = current.Allowed ? TenantModuleStatus.Active : TenantModuleStatus.Inactive;
            WorkspaceCreationChange.EnsureAllowed(from, to, reason);

            var now = clock.UtcNow;
            var enabled = to == TenantModuleStatus.Active;
            await workspaceCreation.SetAllowedAsync(command.TargetTenantId, enabled, cancellationToken);
            changeRepository.Add(TenantChange.ForWorkspaceCreation(
                command.TargetTenantId, Guid.CreateVersion7(), from, to, reason, command.Note, executionContext.SubjectId, now));

            // La acción dice la dirección; los campos, lo mismo que en los proveedores. La nota queda sólo en el historial.
            auditRecorder.Record(
                command.TargetTenantId.Value,
                executionContext.SubjectId,
                enabled ? "tenancy.workspace_creation.enabled" : "tenancy.workspace_creation.disabled",
                "tenant",
                command.TargetTenantId.ToString(),
                "success",
                [
                    $"workspace_creation:{TenantChangeVocabulary.ToText(from)}->{TenantChangeVocabulary.ToText(to)}",
                    $"reason:{TenantChangeVocabulary.ToText(reason)}",
                ],
                now);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }

        // Sin ITenantAccessVersion.BumpAsync: el interruptor no altera permisos, y /auth/me y la creación lo leen de la base.
        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }
}
