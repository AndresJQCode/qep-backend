using BuildingBlocks.Application;
using FluentValidation;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-05: el operador esconde o muestra la entrada de un módulo en el menú del tenant. <c>Hidden</c> es
/// nullable para que el campo ausente sea 422 del validador y no 400 del binder; <c>ModuleKey</c> es texto porque una clave
/// desconocida tiene que dar 422 y no 500.</summary>
public sealed record ChangeModuleMenuVisibilityCommand(
    TenantId TenantId,
    TenantId TargetTenantId,
    string ModuleKey,
    bool? Hidden) : ICommand<OperatorTenantDetailDto>;

public sealed class ChangeModuleMenuVisibilityValidator : AbstractValidator<ChangeModuleMenuVisibilityCommand>
{
    public ChangeModuleMenuVisibilityValidator()
    {
        // ApiExceptionHandler ya normaliza las claves de errors a camelCase, así que este override es redundante (sale con la tarjeta de los OverridePropertyName); el contrato dice errors.hidden.
        RuleFor(command => command.Hidden).NotNull().OverridePropertyName("hidden");
    }
}

public sealed class ChangeModuleMenuVisibilityHandler(
    ITenantRepository tenantRepository,
    ITenantModuleRepository moduleRepository,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IOperatorTenantReader reader,
    IClock clock,
    IValidator<ChangeModuleMenuVisibilityCommand> validator,
    ITenantDeletionRepository deletions)
    : ICommandHandler<ChangeModuleMenuVisibilityCommand, OperatorTenantDetailDto>
{
    public async Task<OperatorTenantDetailDto> HandleAsync(
        ChangeModuleMenuVisibilityCommand command, CancellationToken cancellationToken)
    {
        // operator.modules.manage, como los módulos y los proveedores: mismo rol y misma consola.
        OperatorAuthorization.EnsureAuthorized(executionContext, command.TenantId, OperatorPermissions.ModulesManage, operatorTenant);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // Se compara el texto, sin TenantModuleKey.Parse: una clave inventada no puede dar 500. Antes del candado.
        var supported = TenantModuleKeys.All.FirstOrDefault(key =>
            string.Equals(key.Value, command.ModuleKey, StringComparison.Ordinal) && TenantModule.SupportsMenuHiding(key));
        if (supported is null)
        {
            throw new TenantDomainException(
                TenantModule.MenuHidingNotSupportedCode,
                $"The '{command.ModuleKey}' module cannot be hidden from the menu.");
        }

        var hidden = command.Hidden!.Value;

        await using (var scope = await unitOfWork.BeginTenantChangeScopeAsync(command.TargetTenantId, cancellationToken))
        {
            // Dentro del candado: RequestTenantDeletion toma este mismo candado, así que ninguna eliminación se cuela
            // entre este chequeo y el commit.
            await TenantDeletionGuard.EnsureNotDeletingAsync(deletions, command.TargetTenantId, cancellationToken);
            _ = await tenantRepository.GetAsync(command.TargetTenantId, cancellationToken)
                ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");

            var rows = await moduleRepository.ListByTenantAsync(command.TargetTenantId, cancellationToken);
            var row = rows.SingleOrDefault(value => value.ModuleKey == supported);
            if (row is null && hidden)
            {
                throw new TenantDomainException(
                    TenantModule.MenuHidingRequiresActiveCode,
                    $"The '{supported.Value}' module must be active to hide it from the menu.");
            }

            var before = row?.HiddenInMenu ?? false;
            if (row is not null && row.ChangeMenuVisibility(hidden))
            {
                auditRecorder.Record(
                    command.TargetTenantId.Value,
                    executionContext.SubjectId,
                    hidden ? "tenancy.module.menu_hidden" : "tenancy.module.menu_shown",
                    "tenant",
                    command.TargetTenantId.ToString(),
                    "success",
                    [
                        $"module:{supported.Value}",
                        $"hidden_in_menu:{ToText(before)}->{ToText(hidden)}",
                    ],
                    clock.UtcNow);

                await unitOfWork.SaveChangesAsync(cancellationToken);
                await scope.CommitAsync(cancellationToken);
            }
        }

        // Sin tenant_changes (el estado del módulo no cambia) ni ITenantAccessVersion.BumpAsync (no altera permisos).
        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }

    private static string ToText(bool value) => value ? "true" : "false";
}
