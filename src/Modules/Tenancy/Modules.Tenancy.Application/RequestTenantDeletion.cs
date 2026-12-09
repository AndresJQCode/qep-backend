using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <param name="ConfirmationSlug">El slug de la empresa escrito por el operador, como confirmación.</param>
/// <param name="ExpectedVersion">El If-Match: la versión del agregado de la empresa.</param>
public sealed record RequestTenantDeletionCommand(
    TenantId TenantId,
    TenantId TargetTenantId,
    string? ConfirmationSlug,
    string? Note,
    long ExpectedVersion) : ICommand<OperatorTenantDetailDto>;

/// <summary>Texto libre ⇒ validador (CLAUDE.md). Que el slug coincida lo revisa el handler, con la empresa cargada.</summary>
public sealed class RequestTenantDeletionValidator : AbstractValidator<RequestTenantDeletionCommand>
{
    public RequestTenantDeletionValidator()
    {
        // En Tenancy las claves de errors salen en PascalCase si no se fuerzan; el contrato dice camelCase.
        RuleFor(command => command.ConfirmationSlug).NotEmpty().OverridePropertyName("confirmationSlug");
        RuleFor(command => command.Note).MaximumLength(TenantDeletion.NoteMaxLength).OverridePropertyName("note");
        RuleFor(command => command.ExpectedVersion).GreaterThan(0);
    }
}

/// <summary>Spec 2026-12-08 §2.3: sólo deja anotada la eliminación; el borrado lo hace el proceso en segundo plano. Nada se
/// escribe hasta pasar todos los chequeos.</summary>
public sealed class RequestTenantDeletionHandler(
    ITenantRepository tenantRepository,
    ITenantDeletionRepository deletions,
    ITenantPendingData pendingData,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IOperatorTenantReader reader,
    IClock clock,
    IValidator<RequestTenantDeletionCommand> validator,
    ITenantAccessVersion tenantAccessVersion)
    : ICommandHandler<RequestTenantDeletionCommand, OperatorTenantDetailDto>
{
    public async Task<OperatorTenantDetailDto> HandleAsync(
        RequestTenantDeletionCommand command, CancellationToken cancellationToken)
    {
        OperatorAuthorization.EnsureAuthorized(executionContext, command.TenantId, OperatorPermissions.TenantsDelete, operatorTenant);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        if (operatorTenant.IsOperator(command.TargetTenantId.Value))
        {
            throw new TenantDomainException(
                "tenancy.tenant.operator_cannot_be_deleted",
                "The operator tenant cannot be deleted.");
        }

        // El mismo candado que los cambios de la consola sobre la empresa (spec 2026-12-08, revisión G1), antes de leer nada: sin él,
        // un cambio que ya pasó su guard activaría un módulo y sembraría filas en otros módulos justo después de pedir la eliminación.
        await using (var scope = await unitOfWork.BeginTenantChangeScopeAsync(command.TargetTenantId, cancellationToken))
        {
            var tenant = await tenantRepository.GetAsync(command.TargetTenantId, cancellationToken)
                ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");
            if (tenant.Version != command.ExpectedVersion)
            {
                throw new RequestConcurrencyException("concurrency.conflict", "The tenant changed after it was loaded.");
            }

            await TenantDeletionGuard.EnsureNotDeletingAsync(deletions, tenant.Id, cancellationToken);

            var now = clock.UtcNow;
            tenant.RequestDeletion(now);

            if (!string.Equals(command.ConfirmationSlug!.Trim().ToLowerInvariant(), tenant.Slug, StringComparison.Ordinal))
            {
                throw new ValidationException(
                    [new ValidationFailure("confirmationSlug", "The confirmation does not match the slug of the tenant.")]);
            }

            var tablesWithData = await pendingData.FindTablesWithDataAsync(tenant.Id.Value, cancellationToken);
            if (tablesWithData.Count > 0)
            {
                throw new TenantDomainException(
                    "tenancy.tenant.deletion_unsupported_data",
                    $"The tenant has data that cannot be deleted yet: {string.Join(", ", tablesWithData)}.");
            }

            deletions.Add(TenantDeletion.Request(
                tenant.Id, tenant.Slug, tenant.DisplayName, command.Note, executionContext.SubjectId, now));
            auditRecorder.Record(
                tenant.Id.Value,
                executionContext.SubjectId,
                "tenancy.tenant.deletion_requested",
                "tenant",
                tenant.Id.Value.ToString(),
                "success",
                [$"slug:{tenant.Slug}"],
                now);
            // Como al inactivar: la caché de permisos de la empresa se invalida alrededor del guardado.
            await tenantAccessVersion.BumpAsync(tenant.Id.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }

        // Después del commit, como el resto: la caché se invalida alrededor del guardado.
        await tenantAccessVersion.BumpAsync(command.TargetTenantId.Value, cancellationToken);

        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }
}
