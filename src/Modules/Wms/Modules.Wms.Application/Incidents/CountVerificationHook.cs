using System.Globalization;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Tenancy.Application;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Lo que pasa cuando un <c>Count</c> se cierra (spec 2026-11-26 §8.4), dentro de la transacción del cierre y por el mismo
/// <see cref="TaskClosedNotifier"/> que llaman el operario y el supervisor. Con el conteo <c>Done</c>, compara lo contado con el
/// saldo de esa clave al momento de contar: sin diferencia, el sistema resuelve las novedades que verificaba; con diferencia, propone
/// un ajuste <c>CountVariance</c> (nunca toca el ledger: el movimiento lo hace el ajuste una vez aprobado) y deja una novedad
/// <c>CountVariance</c> que lo sigue. Con el conteo <c>Cancelled</c>, desenlaza esas novedades y quedan abiertas. <b>Nunca toma el
/// <c>count-key</c></b>: ya tiene la fila del <c>Count</c> (orden de bloqueos); numera ajuste y novedad al final.
/// <para>Riesgo T8 #3: lo esperado y el reparto de la diferencia siguen <see cref="BlindCount"/> (Available y Received se cuentan juntos), y sin
/// diferencia devuelve con un <c>Putaway</c> lo que un <c>CrossDock</c> ya cerrado declaró corto y sí estaba.</para>
/// <para><b>Excepción de candados:</b> lee la bodega, el <c>CrossDock</c> de origen y su pedido sin el candado del documento del pedido. La fila del
/// <c>Count</c> ya está tomada y pedir después <c>inventory-document:Order</c> invertiría el orden. Lo que decide son campos que no cambian (tipo,
/// origen, pedido, muelle) y el estado de la tarea: el cierre del <c>CrossDock</c> bloquea la fila de este <c>Count</c> antes de mirar sus
/// novedades (<see cref="CrossDockShorts.PendingCountsAsync"/>), así que o el cierre ve la novedad resuelta, o este gancho ve la tarea cerrada.</para>
/// </summary>
public sealed class CountVerificationHook(
    IIncidentRepository incidents,
    IStockReadQueries stock,
    IAdjustmentRepository adjustments,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    WmsNumberingDay numberingDay,
    IWarehouseTaskRepository tasks,
    IOutboundOrderRepository outboundOrders,
    OutboundReturns returns,
    IWarehouseRepository warehouses)
    : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (task.Type != WarehouseTaskType.Count)
        {
            return;
        }

        var verified = await incidents.ListOpenVerifiedByAsync(task.TenantId, task.Id, cancellationToken);
        switch (task.Status)
        {
            case WarehouseTaskStatus.Cancelled:
                // Nadie contó: las novedades siguen abiertas para que el supervisor las acepte, y la próxima sobre esa clave
                // genera un conteo nuevo.
                foreach (var incident in verified)
                {
                    incident.UnlinkVerification(task.Number, closed.Now);
                }

                return;
            case WarehouseTaskStatus.Done:
                foreach (var line in task.Lines.Where(line => line.Status == TaskLineStatus.Done && line.QuantityCounted is not null))
                {
                    await EvaluateAsync(closed, line, verified, cancellationToken);
                }

                return;
            default:
                return;
        }
    }

    private async Task EvaluateAsync(
        TaskClosed closed, WarehouseTaskLine line, IReadOnlyList<Incident> verified, CancellationToken cancellationToken)
    {
        var task = closed.Task;
        var counted = line.QuantityCounted!.Value;
        var key = new StockKey(
            task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, line.StockStatus);
        // Lo esperado se calcula ahora, con el saldo de la clave, y no se guarda en la línea: el conteo es a ciegas (DA-39). El operario cuenta
        // todo lo del bin sin ver el estado, así que en el muelle de recepción lo esperado suma los estados que se ven juntos (Available y Received,
        // riesgo T8 #3). Fuera del muelle cuenta sólo su clave, como siempre.
        var atDock = await BlindCountOnHand.AtReceivingDockAsync(
            warehouses, task.TenantId, task.WarehouseId.Value, line.FromLocationId.Value, cancellationToken);
        var onHand = await BlindCountOnHand.ReadAsync(stock, task.TenantId, key, atDock, cancellationToken);
        var expected = onHand.Values.Sum();
        var delta = counted - expected;

        // Las novedades que este conteo verifica sobre esta ubicación y variante (el lote lo completa el escaneo del operario). En el muelle un solo
        // Count verifica el bin entero, así que también las de los estados que cuenta junto con el suyo (revisión M2).
        var statuses = BlindCount.StatusesCountedWith(line.StockStatus, atDock);
        var mine = verified
            .Where(incident => incident.LocationId == line.FromLocationId
                && incident.VariantId == line.VariantId
                && statuses.Contains(incident.StockStatus ?? StockStatus.Available))
            .ToList();

        if (delta == 0)
        {
            await ReturnWhatACrossDockShortDidFindAsync(closed, line, mine, cancellationToken);
            foreach (var incident in mine)
            {
                incident.ResolveBySystem(
                    IncidentResolution.Accept, $"Verificada por {task.Number}: sin diferencia.", null, closed.Now);
            }

            return;
        }

        var adjustmentNumber = await adjustments.NextNumberAsync(
            task.TenantId, await numberingDay.OfAsync(task.TenantId, closed.Now, cancellationToken), cancellationToken);
        var adjustment = Adjustment.Propose(
            task.TenantId,
            adjustmentNumber,
            task.OwnerId,
            task.WarehouseId,
            AdjustmentReason.CountVariance,
            task.Number,
            closed.OccurredAt,
            // La diferencia se reparte entre los estados con la regla de BlindCount: el faltante sale primero de la clave verificada.
            [
                .. BlindCount.Split(line.StockStatus, atDock, onHand, delta)
                    .Select(share => AdjustmentLine.Create(line.FromLocationId, line.RequireVariant(), line.LotId, share.Status, share.Delta, null, null)),
            ],
            closed.ActorMemberId,
            closed.Now);
        adjustments.Add(adjustment);
        auditRecorder.Record(
            task.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            AdjustmentProposed,
            Resources.Adjustment,
            adjustment.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["ownerId"] = task.OwnerId.Value.ToString(),
                ["number"] = adjustment.Number,
                ["reason"] = adjustment.Reason.ToString(),
                ["lineCount"] = adjustment.Lines.Count.ToString(CultureInfo.InvariantCulture),
                ["note"] = adjustment.Note,
                ["source"] = "count",
                ["taskNumber"] = task.Number,
            },
            closed.Now);

        var incidentNumber = await incidents.NextNumberAsync(
            task.TenantId, await numberingDay.OfAsync(task.TenantId, closed.Now, cancellationToken), cancellationToken);
        var variance = Incident.Report(
            task.TenantId,
            incidentNumber,
            task.WarehouseId,
            task.OwnerId,
            IncidentType.CountVariance,
            new IncidentSubject(
                task.Id, line.Id, line.FromLocationId, line.RequireVariant(), line.LotId, line.StockStatus, expected, counted),
            $"Conteo {task.Number}: contó {counted.ToString("0.######", CultureInfo.InvariantCulture)} y el sistema tenía "
            + expected.ToString("0.######", CultureInfo.InvariantCulture) + ".",
            null,
            null,
            [],
            closed.ActorMemberId,
            null,
            closed.OperationKey,
            closed.OccurredAt,
            closed.Now);
        variance.AttachAdjustment(adjustment.Id);
        incidents.Add(variance);

        foreach (var incident in mine)
        {
            incident.ResolveBySystem(
                IncidentResolution.Accept, $"Verificada por {task.Number}: ver {variance.Number}.", variance.Id, closed.Now);
        }
    }

    /// <summary>
    /// Riesgo T8 #3: un conteo del muelle sin diferencia dice que lo que el operario declaró corto en un <c>CrossDock</c> sí estaba. El cierre de esa
    /// tarea ya soltó su asignación y no lo devolvió (la línea corta «no estaba», <see cref="CrossDockShorts"/>), así que sin esto quedaría
    /// <c>Available</c> en el muelle, donde ninguna asignación lo toma (D-3) y ningún <c>Putaway</c> lo recoge. Lo devuelve con un <c>Putaway</c> de
    /// devolución del pedido (<see cref="OutboundReturns"/>), como la cancelación (§5.6): por cada novedad que este conteo verifica sobre un
    /// <c>CrossDock</c>, lo que faltaba menos lo que encontró, sin pasar de lo <c>Available</c> del muelle que nadie tiene apartado. Con diferencia no
    /// hace nada: lo decide el ajuste (pendiente, ver el reporte del riesgo 3). Numera con <c>task-seq</c>: aquí no se tomó ninguna otra numeración
    /// ni saldos.
    /// <para>Revisión M1: sólo si el <c>CrossDock</c> ya cerró. Abierto, la fila de la línea corta sigue apartada y el <c>Putaway</c> quedaría
    /// trabado con <c>wms.stock.reserved</c>; lo devuelve su cierre, que ve la novedad resuelta (<see cref="CrossDockShorts.FoundByCountAsync"/>).</para>
    /// </summary>
    private async Task ReturnWhatACrossDockShortDidFindAsync(
        TaskClosed closed, WarehouseTaskLine line, IReadOnlyList<Incident> mine, CancellationToken cancellationToken)
    {
        var task = closed.Task;
        var missingByOrder = new SortedDictionary<Guid, decimal>();
        foreach (var incident in mine.Where(incident => (incident.StockStatus ?? StockStatus.Available) == StockStatus.Available))
        {
            var missing = (incident.ExpectedQty ?? 0m) - (incident.ActualQty ?? 0m);
            if (incident.SourceTaskId is not { } sourceId
                || missing <= 0m
                || await tasks.GetAsync(task.TenantId, sourceId, cancellationToken) is not
                {
                    Type: WarehouseTaskType.CrossDock,
                    SourceType: TaskSourceType.OutboundOrder,
                    SourceId: { } orderId,
                    Status: WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled,
                })
            {
                continue;
            }

            missingByOrder[orderId] = missingByOrder.GetValueOrDefault(orderId) + missing;
        }

        if (missingByOrder.Count == 0)
        {
            return;
        }

        var available = await stock.FindUnreservedAsync(
            task.TenantId,
            new StockKey(task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, StockStatus.Available),
            cancellationToken);
        foreach (var (orderId, missing) in missingByOrder)
        {
            var quantity = Math.Min(missing, available);
            if (quantity <= 0m || await outboundOrders.GetAsync(task.TenantId, orderId, cancellationToken) is not { } order)
            {
                continue;
            }

            await returns.CreateAsync(
                order,
                [new ReturnStock(line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, null, quantity)],
                closed.Now,
                cancellationToken);
            available -= quantity;
        }
    }
}
