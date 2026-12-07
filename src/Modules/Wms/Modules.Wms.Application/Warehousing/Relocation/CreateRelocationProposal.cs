using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Aplanado: la clave del mapa <c>errors</c> es <c>Objective</c> y no <c>Request.Objective</c>.</summary>
public sealed record CreateRelocationProposalCommand(
    Guid TenantId,
    Guid WarehouseId,
    string? Objective,
    string? Scope,
    int? MaxMoves,
    bool ComfortLevelsOnly,
    bool SameAisleOnly) : ICommand<RelocationProposalDto>
{
    public static CreateRelocationProposalCommand From(Guid tenantId, Guid warehouseId, CreateRelocationProposalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            warehouseId,
            request.Objective,
            request.Scope,
            request.MaxMoves,
            request.Rules?.ComfortLevelsOnly ?? false,
            request.Rules?.SameAisleOnly ?? false);
    }
}

/// <summary>Los enums se aceptan sólo por su nombre exacto (<see cref="LocationRules.TryParse{TEnum}"/>).</summary>
public sealed class CreateRelocationProposalValidator : AbstractValidator<CreateRelocationProposalCommand>
{
    public CreateRelocationProposalValidator()
    {
        RuleFor(command => command.Objective)
            .Must(value => LocationRules.TryParse<RelocationObjective>(value, out _))
            .WithMessage("Elige un objetivo: LessTravel, Ergonomics o Balance.");
        RuleFor(command => command.Scope)
            .Must(value => LocationRules.TryParse<RelocationScope>(value, out _))
            .WithMessage("Elige un alcance: ClassA, ClassAB o All.");
        RuleFor(command => command.MaxMoves)
            .Must(value => value is >= 1 and <= RelocationProposal.MaxMovesLimit)
            .WithMessage($"El máximo de movimientos va de 1 a {RelocationProposal.MaxMovesLimit}.");
    }
}

/// <summary>
/// <c>POST /warehouses/{warehouseId}/relocation-proposals</c> (spec 2026-12-07 §6.12). Ruta IK. Orden: permiso → validador → bodega
/// del tenant (403) → membresía → la foto (422 <c>no_layout</c>) → perfil activo (422 <c>no_active_profile</c>) → motor y métricas →
/// guardar la propuesta, su auditoría y el recibo en la misma transacción. Sin candado: sólo inserta. No llama al ledger ni a los
/// repositorios de tareas: calcular no crea tareas ni mueve nada.
/// </summary>
public sealed class CreateRelocationProposalHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    RelocationSnapshotLoader loader,
    IRelocationProposalRepository proposals,
    RelocationComposer composer,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<CreateRelocationProposalCommand> validator)
    : ICommandHandler<CreateRelocationProposalCommand, RelocationProposalDto>
{
    public async Task<RelocationProposalDto> HandleAsync(CreateRelocationProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        var now = clock.UtcNow;
        var snapshot = await loader.LoadAsync(command.TenantId, command.WarehouseId, now, cancellationToken);
        var profileVersion = snapshot.ProfileVersion ?? throw RelocationFailures.NoActiveProfile();

        var parameters = new RelocationPlanParameters(
            Enum.Parse<RelocationObjective>(command.Objective!),
            Enum.Parse<RelocationScope>(command.Scope!),
            command.MaxMoves!.Value,
            new RelocationRules(command.ComfortLevelsOnly, command.SameAisleOnly));
        var moves = RelocationPlanner.Plan(snapshot, parameters);
        var proposal = RelocationProposal.CreateDraft(
            Guid.CreateVersion7(),
            command.TenantId,
            command.WarehouseId,
            parameters.Objective,
            parameters.Scope,
            parameters.MaxMoves,
            parameters.Rules,
            profileVersion,
            snapshot.LayoutVersion,
            snapshot.WindowFrom,
            snapshot.WindowTo,
            snapshot.WindowDays,
            snapshot.TravelOrigin,
            RelocationMetricsCalculator.Before(snapshot),
            RelocationMetricsCalculator.After(snapshot, moves),
            moves,
            member,
            now);

        // El await using deshace todo si guardar lanza OperationReplayedException.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        proposals.Add(proposal);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            RelocationAudit.Created,
            RelocationAudit.Resource,
            proposal.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = command.WarehouseId.ToString(),
                ["objective"] = proposal.Objective.ToString(),
                ["scope"] = proposal.Scope.ToString(),
                ["maxMoves"] = proposal.MaxMoves.ToString(CultureInfo.InvariantCulture),
                ["validCount"] = proposal.ValidCount.ToString(CultureInfo.InvariantCulture),
                ["profileVersion"] = profileVersion.ToString(CultureInfo.InvariantCulture),
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(proposal, proposal.Status, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
