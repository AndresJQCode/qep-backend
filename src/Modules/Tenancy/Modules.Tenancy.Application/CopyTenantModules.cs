using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Audit.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-07: deja los módulos del destino iguales a los efectivos del origen, prendiendo y apagando. Es un
/// endpoint propio y no los dos lotes de <c>modules/changes</c> armados por la pantalla, para que ella no tenga que saber
/// qué es efectivo ni calcular la diferencia, para que todo quede en una transacción y para que la auditoría diga de dónde
/// salió la copia. Un motivo por dirección, porque los de prender y los de apagar son listas distintas.</summary>
public sealed record CopyTenantModulesCommand(
    TenantId TenantId,
    TenantId TargetTenantId,
    Guid? SourceTenantId,
    string? ActivationReason,
    string? DeactivationReason,
    string? Note) : ICommand<OperatorTenantDetailDto>;

public sealed class CopyTenantModulesValidator : AbstractValidator<CopyTenantModulesCommand>
{
    public CopyTenantModulesValidator()
    {
        // ApiExceptionHandler ya normaliza las claves de errors a camelCase, así que este override es redundante (sale con la tarjeta de los OverridePropertyName); el contrato dice camelCase.
        RuleFor(command => command.SourceTenantId)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must((command, source) => source != command.TargetTenantId.Value)
            .WithMessage("The source tenant must be different from the target.")
            .OverridePropertyName("sourceTenantId");
        // Que falte un motivo sólo es error si hay cambios en esa dirección: eso lo sabe el handler.
        RuleFor(command => command.ActivationReason)
            .Must(reason => reason is null || OperatorInput.IsReason(reason))
            .WithMessage("Unknown reason.")
            .OverridePropertyName("activationReason");
        RuleFor(command => command.DeactivationReason)
            .Must(reason => reason is null || OperatorInput.IsReason(reason))
            .WithMessage("Unknown reason.")
            .OverridePropertyName("deactivationReason");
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
    IEnumerable<ITenantModulesActivated> activations,
    ITenantDeletionRepository deletions)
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
            // Dentro del candado: RequestTenantDeletion toma este mismo candado, así que ninguna eliminación se cuela
            // entre este chequeo y el commit.
            await TenantDeletionGuard.EnsureNotDeletingAsync(deletions, command.TargetTenantId, cancellationToken);
            _ = await tenantRepository.GetAsync(command.TargetTenantId, cancellationToken)
                ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");

            var source = await ModuleCopySource.LoadAsync(reader, new TenantId(command.SourceTenantId!.Value), cancellationToken);
            var rows = await moduleRepository.ListByTenantAsync(command.TargetTenantId, cancellationToken);
            var copy = TenantModuleCopy.Plan(
                ModuleCopySource.ActiveKeys(source),
                rows.Where(row => row.Status == TenantModuleStatus.Active).Select(row => row.ModuleKey));
            if (copy.ToActivate.Count == 0 && copy.ToDeactivate.Count == 0)
            {
                throw new TenantDomainException(
                    TenantModuleChangeBatch.NoChangesCode, "The target already has the modules of the source.");
            }

            EnsureReasons(command, copy);
            // El validador ya garantizó que el texto, si viene, es conocido: la conversión no lanza.
            var activationReason = copy.ToActivate.Count > 0
                ? TenantChangeVocabulary.ParseReason(command.ActivationReason!)
                : (ChangeReason?)null;
            var deactivationReason = copy.ToDeactivate.Count > 0
                ? TenantChangeVocabulary.ParseReason(command.DeactivationReason!)
                : (ChangeReason?)null;

            plan = PlanBatches(rows, copy, activationReason, deactivationReason);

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
                else if (change.To == TenantModuleStatus.Active)
                {
                    row.Activate(now);
                }
                else
                {
                    row.Deactivate(now);
                }

                var reason = change.To == TenantModuleStatus.Active ? activationReason!.Value : deactivationReason!.Value;
                changeRepository.Add(TenantChange.ForModule(
                    command.TargetTenantId, batchId, change.Key, change.From, change.To, reason, command.Note,
                    executionContext.SubjectId, now));
            }

            var changed = plan.Select(change =>
                    $"{change.Key.Value}:{(change.From is { } from ? TenantChangeVocabulary.ToText(from) : OperatorTenantModuleDto.NoRowStatus)}->{TenantChangeVocabulary.ToText(change.To)}")
                .ToList();
            if (activationReason is { } activation)
            {
                changed.Add($"activationReason:{TenantChangeVocabulary.ToText(activation)}");
            }

            if (deactivationReason is { } deactivation)
            {
                changed.Add($"deactivationReason:{TenantChangeVocabulary.ToText(deactivation)}");
            }

            changed.Add($"source:{source.TenantId}");
            auditRecorder.Record(
                command.TargetTenantId.Value,
                executionContext.SubjectId,
                "tenancy.tenant_modules.copied",
                "tenant",
                command.TargetTenantId.Value.ToString(),
                "success",
                changed,
                now);

            // Spec 2026-11-13, D-5: la caché de permisos del destino se invalida antes del commit y otra vez después.
            await tenantAccessVersion.BumpAsync(command.TargetTenantId.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }

        await tenantAccessVersion.BumpAsync(command.TargetTenantId.Value, cancellationToken);

        // Sólo lo que pasó a activo, como en modules/changes.
        var activated = plan.Where(change => change.To == TenantModuleStatus.Active).Select(change => change.Key).ToArray();
        if (activated.Length > 0)
        {
            foreach (var activation in activations)
            {
                await activation.OnActivatedAsync(command.TargetTenantId, activated, cancellationToken);
            }
        }

        return await OperatorTenantDetails.LoadAsync(reader, operatorTenant, command.TargetTenantId, cancellationToken);
    }

    private static void EnsureReasons(CopyTenantModulesCommand command, TenantModuleCopyPlan copy)
    {
        var missing = new List<ValidationFailure>();
        if (copy.ToActivate.Count > 0 && command.ActivationReason is null)
        {
            missing.Add(new ValidationFailure("activationReason", "A reason is required to activate modules."));
        }

        if (copy.ToDeactivate.Count > 0 && command.DeactivationReason is null)
        {
            missing.Add(new ValidationFailure("deactivationReason", "A reason is required to deactivate modules."));
        }

        if (missing.Count > 0)
        {
            throw new ValidationException(missing);
        }
    }

    /// <summary>Los mismos dos lotes que haría la consola: primero las activaciones y, sobre el estado que dejan, los
    /// apagados. Los dos se planean antes de escribir, así un motivo de la otra dirección no deja nada a medias. Un lote
    /// vacío no se planea: sería <c>no_changes</c>.</summary>
    private static PlannedModuleChange[] PlanBatches(
        IReadOnlyList<TenantModule> rows, TenantModuleCopyPlan copy, ChangeReason? activationReason,
        ChangeReason? deactivationReason)
    {
        var stored = rows.ToDictionary(row => row.ModuleKey, row => row.Status);
        var planned = new List<PlannedModuleChange>();
        Add(copy.ToActivate, TenantModuleStatus.Active, activationReason);
        Add(copy.ToDeactivate, TenantModuleStatus.Inactive, deactivationReason);
        return TenantModuleKeys.All.SelectMany(key => planned.Where(change => change.Key == key)).ToArray();

        void Add(IReadOnlyList<TenantModuleKey> keys, TenantModuleStatus to, ChangeReason? reason)
        {
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var change in TenantModuleChangeBatch.Plan(
                         stored, keys.Select(key => new RequestedModuleChange(key, to)).ToArray(), reason!.Value))
            {
                planned.Add(change);
                stored[change.Key] = change.To;
            }
        }
    }
}
