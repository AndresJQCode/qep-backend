using BuildingBlocks.Application;
using FluentValidation;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-07: prende en el destino lo que el origen tiene efectivo. Es un endpoint propio y no el lote de
/// <c>modules/changes</c> armado por la pantalla, para que ella no tenga que saber qué es efectivo ni restar lo que el
/// destino ya tiene, y para que la auditoría diga de dónde salió la copia.</summary>
public sealed record CopyTenantModulesCommand(
    TenantId TenantId,
    TenantId TargetTenantId,
    Guid? SourceTenantId,
    string? Reason,
    string? Note) : ICommand<OperatorTenantDetailDto>;

public sealed class CopyTenantModulesValidator : AbstractValidator<CopyTenantModulesCommand>
{
    public CopyTenantModulesValidator()
    {
        // En Tenancy las claves de errors salen en PascalCase si no se fuerzan; el contrato dice camelCase.
        RuleFor(command => command.SourceTenantId)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must((command, source) => source != command.TargetTenantId.Value)
            .WithMessage("The source tenant must be different from the target.")
            .OverridePropertyName("sourceTenantId");
        RuleFor(command => command.Reason)
            .Must(OperatorInput.IsReason)
            .WithMessage("Unknown reason.")
            .OverridePropertyName("reason");
        RuleFor(command => command.Note).MaximumLength(TenantChange.NoteMaxLength).OverridePropertyName("note");
    }
}

public sealed class CopyTenantModulesHandler(
    ITenantRepository tenantRepository,
    ITenantModuleRepository moduleRepository,
    ITenantChangeRepository changeRepository,
    ITenancyUnitOfWork unitOfWork,
    IAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IOperatorTenantReader reader,
    IClock clock,
    IValidator<CopyTenantModulesCommand> validator,
    ITenantAccessVersion tenantAccessVersion,
    IEnumerable<ITenantModulesActivated> activations)
    : ICommandHandler<CopyTenantModulesCommand, OperatorTenantDetailDto>
{
    public async Task<OperatorTenantDetailDto> HandleAsync(CopyTenantModulesCommand command, CancellationToken cancellationToken)
    {
        OperatorAuthorization.EnsureAuthorized(executionContext, command.TenantId, OperatorPermissions.ModulesManage, operatorTenant);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        IReadOnlyList<PlannedModuleChange> plan;
        // Candado sólo del destino, antes de leer nada. El origen se lee sin candado: tomar los dos podría bloquearse
        // en cruz (A→B y B→A a la vez) y la copia es una foto del origen.
        await using (var scope = await unitOfWork.BeginTenantChangeScopeAsync(command.TargetTenantId, cancellationToken))
        {
            _ = await tenantRepository.GetAsync(command.TargetTenantId, cancellationToken)
                ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");

            var source = await ModuleCopySource.LoadAsync(reader, new TenantId(command.SourceTenantId!.Value), cancellationToken);
            var rows = await moduleRepository.ListByTenantAsync(command.TargetTenantId, cancellationToken);
            var copy = TenantModuleCopy.Plan(
                ModuleCopySource.ActiveKeys(source),
                rows.Where(row => row.Status == TenantModuleStatus.Active).Select(row => row.ModuleKey));

            // El validador ya garantizó que el texto es conocido: la conversión no lanza.
            var reason = TenantChangeVocabulary.ParseReason(command.Reason!);
            // El mismo lote de la consola: un destino que ya tiene todo es no_changes y un motivo de apagado,
            // reason_not_allowed, sin escribir nada.
            plan = TenantModuleChangeBatch.Plan(
                rows.ToDictionary(row => row.ModuleKey, row => row.Status),
                copy.ToActivate.Select(key => new RequestedModuleChange(key, TenantModuleStatus.Active)).ToArray(),
                reason);

            var now = clock.UtcNow;
            var batchId = Guid.CreateVersion7();
            foreach (var change in plan)
            {
                var row = rows.SingleOrDefault(value => value.ModuleKey == change.Key);
                if (row is null)
                {
                    moduleRepository.Add(TenantModule.Create(
                        command.TargetTenantId, change.Key, TenantModuleSources.Operator, now, note: null));
                }
                else
                {
                    row.Activate(now);
                }

                changeRepository.Add(TenantChange.ForModule(
                    command.TargetTenantId, batchId, change.Key, change.From, change.To, reason, command.Note,
                    executionContext.SubjectId, now));
            }

            auditRecorder.Record(
                command.TargetTenantId.Value,
                executionContext.SubjectId,
                "tenancy.tenant_modules.copied",
                "tenant",
                command.TargetTenantId.Value.ToString(),
                "success",
                plan.Select(change =>
                        $"{change.Key.Value}:{(change.From is { } from ? TenantChangeVocabulary.ToText(from) : OperatorTenantModuleDto.NoRowStatus)}->{TenantChangeVocabulary.ToText(change.To)}")
                    .Append($"reason:{TenantChangeVocabulary.ToText(reason)}")
                    .Append($"source:{source.TenantId}")
                    .ToArray(),
                now);

            // Spec 2026-11-13, D-5: la caché de permisos del destino se invalida antes del commit y otra vez después.
            await tenantAccessVersion.BumpAsync(command.TargetTenantId.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }

        await tenantAccessVersion.BumpAsync(command.TargetTenantId.Value, cancellationToken);

        // Todo el plan son activaciones (nunca vacío: vacío ya habría sido no_changes).
        var activated = plan.Select(change => change.Key).ToArray();
        foreach (var activation in activations)
        {
            await activation.OnActivatedAsync(command.TargetTenantId, activated, cancellationToken);
        }

        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }
}
