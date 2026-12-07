using System.Globalization;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ApproveRelocationProposalCommand(Guid TenantId, Guid WarehouseId, Guid ProposalId) : ICommand<RelocationProposalDto>;

/// <summary>Si los movimientos válidos de una propuesta todavía se pueden cumplir (spec 2026-12-07 §6.10 y §6.11), sin base. La
/// definición de «válido» es la de <see cref="RelocationChecks"/>, la misma del cálculo; los inválidos no se revisan.</summary>
internal static class RelocationRevalidation
{
    /// <summary>El origen tiene exactamente los mismos lotes y cantidades y sigue libre, y el destino sigue siendo candidato, del
    /// mismo tipo de picking que el origen y apto.</summary>
    public static bool StillHolds(RelocationSnapshot snapshot, IReadOnlyList<RelocationMove> moves)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(moves);

        var bins = snapshot.Bins.ToDictionary(bin => bin.Id);
        var contents = ContentsOf(snapshot);

        return moves.Where(move => move.Valid).All(move =>
            contents.TryGetValue((move.FromLocationId, move.OwnerId, move.VariantId), out var content)
            && content.Lines.SequenceEqual(move.Lines)
            && RelocationChecks.CheckSource(content, snapshot.OpenLines) is null
            && bins.TryGetValue(move.ToLocationId, out var target)
            && target.AllowsPicking == bins[move.FromLocationId].AllowsPicking
            && RelocationChecks.CheckTarget(
                target, content.Units, snapshot.VariantTraits.GetValueOrDefault(move.VariantId), snapshot.OpenLines) is null);
    }

    /// <summary>Con la numeración de tareas ya tomada: lo único que pudo cambiar desde la foto son las líneas abiertas. Sólo se llama
    /// después de <see cref="StillHolds"/>.</summary>
    public static bool StillFree(RelocationSnapshot snapshot, IReadOnlyList<RelocationMove> moves, RelocationOpenLines openLines)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(moves);

        var bins = snapshot.Bins.ToDictionary(bin => bin.Id);
        var contents = ContentsOf(snapshot);

        return moves.Where(move => move.Valid).All(move =>
            RelocationChecks.CheckSource(contents[(move.FromLocationId, move.OwnerId, move.VariantId)], openLines) is null
            && !RelocationChecks.IsTargetBlocked(bins[move.ToLocationId], openLines));
    }

    private static Dictionary<(Guid LocationId, Guid OwnerId, Guid VariantId), RelocationContent> ContentsOf(RelocationSnapshot snapshot) =>
        snapshot.Contents.ToDictionary(content => (content.LocationId, content.OwnerId, content.VariantId));
}

/// <summary>
/// <c>POST /warehouses/{warehouseId}/relocation-proposals/{id}/approve</c> (spec 2026-12-07 §6.11). Ruta IK; exige
/// <c>wms.intelligence.manage</c> y <c>wms.task.manage</c>. El orden de candados es <c>relocation-proposal</c> → <c>task-seq</c>:
/// el primero serializa dos aprobaciones de la misma propuesta y el segundo impide que otra tarea se cuele entre la última revisión y
/// las que se crean aquí. No aparta stock (DA-26): lo valida el ledger al confirmar cada tarea.
/// </summary>
public sealed class ApproveRelocationProposalHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    IRelocationProposalRepository proposals,
    RelocationSnapshotLoader loader,
    IRelocationReadStore reads,
    IWarehouseLayoutReadStore layouts,
    IOperatingProfileRepository operatingProfiles,
    IVariantProfileRepository variantProfiles,
    IWarehouseTaskRepository tasks,
    WmsNumberingDay numberingDay,
    RelocationComposer composer,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<ApproveRelocationProposalCommand, RelocationProposalDto>
{
    private const string TaskNote = "Reubicación aprobada en Warehouse Studio";

    public async Task<RelocationProposalDto> HandleAsync(ApproveRelocationProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await EnsureAsync(command, WmsPermissions.IntelligenceManage, ownerId: null, cancellationToken);
        await EnsureAsync(command, WmsPermissions.TaskManage, ownerId: null, cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        // P-8, como al crear un movimiento: el perfil por defecto de cada variante nace antes de la transacción. Los movimientos de una
        // propuesta no cambian, así que leerlos antes del candado es seguro.
        var preview = await proposals.FindUntrackedAsync(command.TenantId, command.WarehouseId, command.ProposalId, cancellationToken)
            ?? throw RelocationFailures.NotFound();
        foreach (var variantId in preview.Moves.Where(move => move.Valid).Select(move => move.VariantId).Distinct().Order())
        {
            await variantProfiles.GetOrCreateDefaultAsync(command.TenantId, variantId, cancellationToken);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"relocation-proposal:{command.ProposalId:N}", cancellationToken);

        var proposal = await proposals.FindAsync(command.TenantId, command.WarehouseId, command.ProposalId, cancellationToken)
            ?? throw RelocationFailures.NotFound();
        if (proposal.Status is RelocationProposalStatus.Approved or RelocationProposalStatus.Discarded)
        {
            throw RelocationFailures.AlreadyResolved();
        }

        if (proposal.Status == RelocationProposalStatus.Stale)
        {
            throw RelocationFailures.Stale();
        }

        var now = clock.UtcNow;
        var snapshot = await FreshSnapshotAsync(proposal, now, cancellationToken);
        if (snapshot is null)
        {
            // La marca se confirma aunque la respuesta sea 409: la próxima lectura ya la muestra vencida. No deja recibo ni auditoría.
            proposal.MarkStale(now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw RelocationFailures.Stale();
        }

        var valid = proposal.Moves.Where(move => move.Valid).OrderBy(move => move.Ordinal).ToList();
        foreach (var ownerId in valid.Select(move => move.OwnerId).Distinct().Order())
        {
            await EnsureAsync(command, WmsPermissions.TaskManage, ownerId, cancellationToken);
        }

        var taskIdByOrdinal = await CreateTasksAsync(command, proposal, snapshot, valid, member, now, cancellationToken);

        proposal.Approve(member, now, taskIdByOrdinal);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            RelocationAudit.Approved,
            RelocationAudit.Resource,
            proposal.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = command.WarehouseId.ToString(),
                ["taskCount"] = taskIdByOrdinal.Count.ToString(CultureInfo.InvariantCulture),
                ["validCount"] = proposal.ValidCount.ToString(CultureInfo.InvariantCulture),
                ["profileVersion"] = proposal.BasedOnProfileVersion.ToString(CultureInfo.InvariantCulture),
                ["taskIds"] = string.Join(',', valid.Select(move => taskIdByOrdinal[move.Ordinal])),
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(proposal, proposal.Status, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    private Task EnsureAsync(
        ApproveRelocationProposalCommand command, string permission, Guid? ownerId, CancellationToken cancellationToken) =>
        authorization.EnsureAsync(executionContext, command.TenantId, permission, ownerId, command.WarehouseId, cancellationToken);

    /// <summary>La foto de ahora si la propuesta todavía se puede cumplir (§6.10); <c>null</c> si venció. Primero lo barato (24 horas,
    /// plano y perfil), que además evita armar la foto de una bodega cuyo plano ya no existe.</summary>
    private async Task<RelocationSnapshot?> FreshSnapshotAsync(
        RelocationProposal proposal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var layout = await layouts.GetLayoutAsync(proposal.TenantId, proposal.WarehouseId, cancellationToken);
        var active = await operatingProfiles.FindActiveAsync(proposal.TenantId, proposal.WarehouseId, cancellationToken);
        if (proposal.EffectiveStatus(now, layout.Version, active?.Number) == RelocationProposalStatus.Stale)
        {
            return null;
        }

        var snapshot = await loader.LoadAsync(proposal.TenantId, proposal.WarehouseId, now, cancellationToken);
        return RelocationRevalidation.StillHolds(snapshot, proposal.Moves) ? snapshot : null;
    }

    // Una tarea Move por movimiento válido, en el orden del motor. La numeración cuenta las tareas ya guardadas, así que los números de
    // todas se piden de una vez.
    private async Task<Dictionary<int, Guid>> CreateTasksAsync(
        ApproveRelocationProposalCommand command,
        RelocationProposal proposal,
        RelocationSnapshot snapshot,
        List<RelocationMove> valid,
        Guid member,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var taskIdByOrdinal = new Dictionary<int, Guid>(valid.Count);
        if (valid.Count == 0)
        {
            return taskIdByOrdinal;
        }

        var numbers = await tasks.NextNumbersAsync(
            command.TenantId, await numberingDay.OfAsync(command.TenantId, now, cancellationToken), valid.Count, cancellationToken);

        // Con task-seq tomado: una tarea creada entre la foto y la numeración ya está confirmada y se ve aquí. No se marca vencida
        // (la carrera es rara y el siguiente intento la marca).
        var openLines = new RelocationOpenLines(
            await reads.ListOpenTaskLinesAsync(command.TenantId, command.WarehouseId, cancellationToken));
        if (!RelocationRevalidation.StillFree(snapshot, valid, openLines))
        {
            throw RelocationFailures.Stale();
        }

        for (var index = 0; index < valid.Count; index++)
        {
            var move = valid[index];
            var task = WarehouseTask.CreateMove(
                command.TenantId,
                numbers[index],
                new WarehouseId(command.WarehouseId),
                new OwnerId(move.OwnerId),
                priority: null,
                dueAt: null,
                TaskNote,
                [.. move.Lines.Select(line => WarehouseTaskLine.Create(
                    move.VariantId,
                    line.LotId is { } lot ? new LotId(lot) : null,
                    StockStatus.Available,
                    new LocationId(move.FromLocationId),
                    new LocationId(move.ToLocationId),
                    line.Quantity))],
                null,
                publish: true,
                member,
                now);
            tasks.Add(task);
            taskIdByOrdinal[move.Ordinal] = task.Id;

            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                TaskCreated,
                Resources.Task,
                task.Id.ToString(),
                new Dictionary<string, string?>
                {
                    ["ownerId"] = move.OwnerId.ToString(),
                    ["number"] = task.Number,
                    ["lineCount"] = task.Lines.Count.ToString(CultureInfo.InvariantCulture),
                    ["relocationProposalId"] = proposal.Id.ToString(),
                },
                now);
        }

        return taskIdByOrdinal;
    }
}
