using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec T7 §6.1: termina el empaque. Ruta IK.</summary>
public sealed record FinishPackRequest(Guid LeaseToken, DateTimeOffset? OccurredAt, string? DeviceId) : IIdempotentRequest;

public sealed record FinishPackCommand(Guid TenantId, Guid TaskId, Guid LeaseToken, DateTimeOffset? OccurredAt, string DeviceId)
    : ICommand<TaskDto>
{
    public static FinishPackCommand From(Guid tenantId, Guid taskId, FinishPackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, request.LeaseToken, request.OccurredAt, request.DeviceId?.Trim() ?? string.Empty);
    }
}

public sealed class FinishPackValidator : AbstractValidator<FinishPackCommand>
{
    public FinishPackValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

/// <summary>422 <c>wms.pack.loose_stock_left</c>: queda mercancía suelta del pedido en una estación; <c>quantity</c> dice cuánta.</summary>
public sealed class PackLooseStockLeftException(decimal quantity)
    : DomainException(WmsErrorCodes.PackLooseStockLeft, "Todavía hay mercancía del pedido suelta en la estación: empácala antes de terminar."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?> { ["quantity"] = quantity };
}

/// <summary>422 <c>wms.pack.box_open</c>: hay placas abiertas con saldo; <c>handlingUnitIds</c> dice cuáles.</summary>
public sealed class PackBoxOpenException(IReadOnlyList<Guid> handlingUnitIds)
    : DomainException(WmsErrorCodes.PackBoxOpen, "Cierra las placas que tienen mercancía antes de terminar."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["handlingUnitIds"] = handlingUnitIds };
}

/// <summary>422 <c>wms.task.blocked_by_incident</c>: una novedad abierta impide terminar; <c>incidentIds</c> dice cuáles.</summary>
public sealed class TaskBlockedByIncidentException(IReadOnlyList<Guid> incidentIds)
    : DomainException(WmsErrorCodes.TaskBlockedByIncident, "Hay una novedad abierta que tiene que resolverse antes de terminar."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?> { ["incidentIds"] = incidentIds };
}

/// <summary>422 <c>wms.outbound.order_changed</c> (spec T7 §5.5): el pedido de Quotations ya no es el que se liberó. La novedad ya se guardó.</summary>
public sealed class OutboundOrderChangedException(Guid incidentId, long orderVersion)
    : DomainException(
        WmsErrorCodes.OutboundOrderChanged, "El pedido cambió después de liberarlo: un supervisor tiene que revisarlo antes de terminar."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["incidentId"] = incidentId,
        ["orderVersion"] = orderVersion,
    };
}

/// <summary>Una línea física del pedido de Quotations, como la guarda la novedad <c>OrderChanged</c> en su <c>RawPayload</c>.</summary>
public sealed record OrderChangedLine(Guid OrderLineId, Guid VariantId, decimal Quantity);

/// <summary>Lo que la novedad <c>OrderChanged</c> guarda del pedido de Quotations al detectarlo (spec T7 §5.5): la versión vista y sus líneas físicas.
/// Un <c>Accept</c> deja pasar el siguiente <c>finish</c> sólo si Quotations sigue igual a esto.</summary>
public sealed record OrderChangedSnapshot(long OrderVersion, bool Preparable, IReadOnlyList<OrderChangedLine> Lines)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static OrderChangedSnapshot? FromJson(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<OrderChangedSnapshot>(json, JsonSerializerOptions.Web);

    /// <summary>La foto de Quotations: sólo las líneas físicas con variante y cantidad (como al liberar); <c>Preparable</c> si el pedido sigue
    /// <c>Open</c> y <c>NotPrepared</c>. Un pedido que ya no existe no es preparable.</summary>
    public static OrderChangedSnapshot Of(WmsSourceOrder? source, long fallbackVersion) =>
        source is null
            ? new OrderChangedSnapshot(fallbackVersion, false, [])
            : new OrderChangedSnapshot(
                source.Version,
                source.Status == WmsOrderStatus.Open && source.Fulfillment == WmsOrderFulfillment.NotPrepared,
                [
                    .. source.Lines
                        .Where(line => line.IsPhysical && line.Quantity > 0m)
                        .OrderBy(line => line.LineId)
                        .Select(line => new OrderChangedLine(line.LineId, line.VariantId, line.Quantity)),
                ]);

    public bool SameLinesAs(IReadOnlyList<OrderChangedLine> other) =>
        Lines.Count == other.Count && Lines.OrderBy(line => line.OrderLineId).SequenceEqual(other.OrderBy(line => line.OrderLineId));
}

/// <summary>Spec T7 §5.4 «Cierre del <c>Pack</c>» y §6.3: lo que falta para terminar un empaque, calculado igual por <c>finish</c> y por la ficha
/// (<c>TaskDto.FinishBlockers</c>). No lee Quotations: eso es de <c>finish</c>.</summary>
public sealed record PackFinishState(
    decimal LooseQuantity,
    IReadOnlyList<Guid> OpenBoxesWithStock,
    IReadOnlyList<HandlingUnit> EmptyOpenBoxes,
    IReadOnlyList<HandlingUnit> ActiveBoxes,
    IReadOnlyList<Incident> OpenOrderChanges,
    IReadOnlyList<Guid> OtherBlockingIncidents,
    IReadOnlyList<Reservation> PackedRows,
    OutboundOrderStatus OrderStatus = OutboundOrderStatus.Picked,
    decimal FreeInBoxes = 0m,
    decimal OutsideStations = 0m)
{
    /// <summary>Revisión T7a #2: sólo un pedido <c>Picked</c> se marca <c>Packed</c>. Uno que volvió a <c>Short</c> o <c>Picking</c> (un faltante de
    /// empaque que espera stock o un repick en curso, D-12) no se termina hasta que llegue lo que falta o el supervisor acepte el faltante.</summary>
    public bool OrderReady => OrderStatus == OutboundOrderStatus.Picked;

    /// <summary>Revisión final T7 G1: lo que un <c>Adjust</c> soltó dentro de una placa del pedido sigue ahí, sin asignación, hasta que su <c>Putaway</c>
    /// de devolución lo saque. Terminar antes llevaría lo libre al carril (el <c>Stage</c> mueve la placa entera) o lo cerraría con saldo al despachar.
    /// Revisión final T7 G2: además, toda fila abierta del pedido tiene que estar en una estación (suelta o en placa). Una en otro lado (la A que una
    /// <c>Exchange</c> abierta todavía no trajo, con su novedad aceptada a mano) se quedaría sin empacar ni despachar.
    /// Responde la transición inválida, como un pedido fuera de <c>Picked</c> (V-21): no se inventó un código.</summary>
    public bool StockSettled => FreeInBoxes <= 0m && OutsideStations <= 0m;

    public IReadOnlyList<string> Blockers()
    {
        var blockers = new List<string>();
        if (!OrderReady || !StockSettled)
        {
            blockers.Add(WmsErrorCodes.OutboundInvalidTransition);
        }

        if (LooseQuantity > 0m)
        {
            blockers.Add(WmsErrorCodes.PackLooseStockLeft);
        }

        if (OpenBoxesWithStock.Count > 0)
        {
            blockers.Add(WmsErrorCodes.PackBoxOpen);
        }

        if (OpenOrderChanges.Count > 0)
        {
            blockers.Add(WmsErrorCodes.OutboundOrderChanged);
        }

        if (OtherBlockingIncidents.Count > 0)
        {
            blockers.Add(WmsErrorCodes.TaskBlockedByIncident);
        }

        return blockers;
    }
}

/// <summary>Arma el <see cref="PackFinishState"/> de un <c>Pack</c>: lo suelto del pedido en estaciones <c>Packing</c>, sus placas y las novedades que
/// nacieron de la tarea.</summary>
public sealed class PackFinishReader(
    IOutboundReservations reservations,
    IWarehouseRepository warehouses,
    IHandlingUnitRepository units,
    IIncidentRepository incidents,
    IWmsUnitOfWork unitOfWork)
{
    public async Task<PackFinishState> ReadAsync(WarehouseTask pack, OutboundOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(order);

        // Las consultas leen la base: el resto que el ledger acaba de partir (una fila suelta nueva) tiene que estar enviado.
        await unitOfWork.FlushAsync(cancellationToken);
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var stations = warehouse.Locations
            .Where(location => location.Role == LocationRole.Packing && !location.IsVirtual)
            .Select(location => location.Id.Value)
            .ToHashSet();
        var located = await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken);
        var rows = located
            .Where(row => row.LocationId is { } location && stations.Contains(location))
            .ToList();
        var boxes = (await units.ListBySourceAsync(order.TenantId, HandlingUnitSources.OutboundOrder, order.Id, cancellationToken))
            .Where(unit => unit.Status != HandlingUnitStatus.Closed)
            .ToList();
        var contents = await units.ListContentsAsync(order.TenantId, [.. boxes.Select(unit => unit.Id)], cancellationToken);
        var stocked = contents.Select(content => content.HandlingUnitId).ToHashSet();
        var related = await incidents.ListBySourceTaskAsync(order.TenantId, pack.Id, cancellationToken);
        var open = related.Where(incident => incident.Status is IncidentStatus.Open or IncidentStatus.InReview).ToList();
        // §5.10: un producto equivocado nace del Pick (su source_task_id), no del Pack; bloquea mientras siga abierto.
        var wrongItems = await incidents.ListOpenWrongItemsOfOrderAsync(order.TenantId, order.Id, cancellationToken);

        return new PackFinishState(
            rows.Where(row => row.HandlingUnitId is null).Sum(row => row.Quantity),
            [.. boxes.Where(unit => unit.Status == HandlingUnitStatus.Building && stocked.Contains(unit.Id)).Select(unit => unit.Id)],
            [.. boxes.Where(unit => unit.Status == HandlingUnitStatus.Building && !stocked.Contains(unit.Id))],
            [.. boxes.Where(unit => unit.Status == HandlingUnitStatus.Active)],
            [.. open.Where(incident => incident.Type == IncidentType.OrderChanged)],
            [
                .. open.Where(incident => incident.Type != IncidentType.OrderChanged && IncidentCatalog.BlocksTheTask(incident.Type))
                    .Select(incident => incident.Id)
                    .Concat(wrongItems)
                    .Distinct(),
            ],
            [.. rows.Where(row => row.HandlingUnitId is not null)],
            order.Status,
            FreeIn(contents, located),
            located.Where(row => row.LocationId is not { } location || !stations.Contains(location)).Sum(row => row.Quantity));
    }

    // Lo que hay en las placas del pedido sin una fila de asignación que lo respalde, por placa (G1).
    private static decimal FreeIn(IReadOnlyList<HandlingUnitContent> contents, IReadOnlyList<Reservation> located) =>
        contents
            .GroupBy(content => content.HandlingUnitId)
            .Sum(box => Math.Max(
                0m,
                box.Sum(content => content.Quantity)
                - located.Where(row => row.HandlingUnitId == box.Key).Sum(row => row.Quantity)));

    /// <summary>La última <c>OrderChanged</c> aceptada de la tarea, si la hay (spec T7 §5.5).</summary>
    public async Task<OrderChangedSnapshot?> LastAcceptedAsync(WarehouseTask pack, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var accepted = (await incidents.ListBySourceTaskAsync(pack.TenantId, pack.Id, cancellationToken))
            .Where(incident => incident.Type == IncidentType.OrderChanged
                && incident.Status == IncidentStatus.Resolved
                && incident.Resolution == IncidentResolution.Accept)
            .OrderByDescending(incident => incident.ResolvedAt)
            .FirstOrDefault();
        return OrderChangedSnapshot.FromJson(accepted?.RawPayload);
    }
}

/// <summary>
/// Spec T7 §5.4 «Cierre del <c>Pack</c>», §5.5 y §5.6: termina el empaque. Exige, en este orden, que no quede nada suelto del pedido en las
/// estaciones (422 <c>wms.pack.loose_stock_left</c>), ninguna placa abierta con saldo (422 <c>wms.pack.box_open</c>; las vacías se cierran solas),
/// ninguna novedad que bloquee (una <c>OrderChanged</c> abierta responde otra vez su 422 sin crear otra; las demás, 422
/// <c>wms.task.blocked_by_incident</c>) y que Quotations siga siendo el pedido liberado <b>por líneas físicas</b>, no por versión (D-4). Si cambió,
/// la novedad <c>OrderChanged</c> se guarda antes del 422 <c>wms.outbound.order_changed</c>. Con todo eso, en una transacción: la tarea <c>Done</c>,
/// el pedido <c>Packed</c> y <c>wms.outbound.packed.v1</c>. <b>No</b> llama al ledger. Ruta IK.
/// </summary>
public sealed class FinishPackHandler(
    OperatorLineRunner runner,
    IOutboundOrderRepository outboundOrders,
    PackFinishReader reader,
    IWmsOrderReader orders,
    IIncidentRepository incidents,
    IHandlingUnitRepository units,
    IWarehouseTaskRepository tasks,
    IWmsEventPublisher events,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay,
    IClock clock,
    IValidator<FinishPackCommand> validator)
    : ICommandHandler<FinishPackCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(FinishPackCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunTaskAsync(
            new OperatorTaskRequest(command.TenantId, command.TaskId, command.LeaseToken, command.DeviceId, occurredAt, "finish", command),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        FinishPackCommand command, DateTimeOffset occurredAt, OperatorTaskContext context, CancellationToken cancellationToken)
    {
        var task = context.Task;
        if (task.Type != WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(task.Status.ToString(), "finish");
        }

        var order = await PackRules.RequireOrderAsync(outboundOrders, task, cancellationToken);
        var state = await reader.ReadAsync(task, order, cancellationToken);
        if (!state.OrderReady || !state.StockSettled)
        {
            throw new OutboundTransitionException(order.Status.ToString(), "Pack");
        }

        if (state.LooseQuantity > 0m)
        {
            throw new PackLooseStockLeftException(state.LooseQuantity);
        }

        if (state.OpenBoxesWithStock.Count > 0)
        {
            throw new PackBoxOpenException(state.OpenBoxesWithStock);
        }

        if (state.OpenOrderChanges.Count > 0)
        {
            var open = state.OpenOrderChanges[0];
            throw new OutboundOrderChangedException(open.Id, OrderChangedSnapshot.FromJson(open.RawPayload)?.OrderVersion ?? order.SourceVersion);
        }

        if (state.OtherBlockingIncidents.Count > 0)
        {
            throw new TaskBlockedByIncidentException(state.OtherBlockingIncidents);
        }

        // §5.5 (D-4): la lectura de Quotations va antes de numerar nada.
        var seen = OrderChangedSnapshot.Of(await orders.GetAsync(order.TenantId, order.OrderId, cancellationToken), order.SourceVersion);
        if (!seen.Preparable || !seen.SameLinesAs(SnapshotOf(order)))
        {
            var accepted = await reader.LastAcceptedAsync(task, cancellationToken);
            // §5.5: un Accept deja pasar si Quotations sigue como estaba al aceptarlo. Si ya no era preparable (anulado, archivado, preparado a
            // mano) y sigue sin serlo, pasa igual: Quotations ignorará el packed (revisión T7a #1).
            var stillAsAccepted = accepted is not null
                && (seen.Preparable ? accepted.Preparable && seen.SameLinesAs(accepted.Lines) : !accepted.Preparable);
            if (!stillAsAccepted)
            {
                var incident = await ReportOrderChangedAsync(task, order, seen, context, occurredAt, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                throw new OutboundOrderChangedException(incident.Id, seen.OrderVersion);
            }
        }

        var now = clock.UtcNow;
        // Una placa abierta y vacía se cierra sola (regla 3 de §16.2), con su fila bloqueada.
        foreach (var empty in state.EmptyOpenBoxes)
        {
            if (await units.LockAsync(task.TenantId, empty.Id, cancellationToken)
                && await units.GetAsync(task.TenantId, empty.Id, cancellationToken) is { } box)
            {
                box.CloseWhenEmpty(now);
            }
        }

        task.FinishPack(context.MemberId, command.LeaseToken, command.DeviceId, now, occurredAt, context.MemberIsBusy);
        var packed = order.Lines.ToDictionary(
            line => line.Id,
            line => state.PackedRows.Where(row => row.DemandLineId == line.OrderLineId).Sum(row => row.Quantity));
        order.MarkPacked(packed, context.MemberId, now);
        events.PublishOutboundPacked(
            new OutboundPackedEvent(
                order.TenantId,
                order.Id,
                order.OrderId,
                order.OrderNumber,
                order.WarehouseId,
                now,
                context.MemberId,
                seen.OrderVersion,
                order.Lines.Any(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityPacked < line.QuantityRequested),
                state.ActiveBoxes.Count,
                [
                    .. order.Lines
                        .Where(line => line.LineStatus != OutboundLineStatus.Cancelled)
                        .OrderBy(line => line.Position)
                        .Select(line => new OutboundPackedLine(line.OrderLineId, line.VariantId, line.QuantityRequested, line.QuantityPacked)),
                ]),
            now);

        // §5.7: el alistamiento del pedido, una línea por placa Active. Numera después de la lectura de Quotations y sin ledger (§7).
        if (state.ActiveBoxes.Count > 0)
        {
            var number = await tasks.NextNumberAsync(
                task.TenantId, await numberingDay.OfAsync(task.TenantId, now, cancellationToken), cancellationToken);
            tasks.Add(WarehouseTask.CreateStage(
                task.TenantId,
                number,
                task.WarehouseId,
                task.OwnerId,
                [.. state.ActiveBoxes.OrderBy(box => box.CreatedAt).ThenBy(box => box.Id)
                    .Select(box => WarehouseTaskLine.CreateStage(box.Id, new LocationId(box.CurrentLocationId)))],
                order.Id,
                order.DueAt,
                now));
        }
    }

    private static List<OrderChangedLine> SnapshotOf(OutboundOrder order) =>
        [
            .. order.Lines
                .Where(line => line.LineStatus != OutboundLineStatus.Cancelled)
                .Select(line => new OrderChangedLine(line.OrderLineId, line.VariantId, line.QuantityRequested)),
        ];

    private async Task<Incident> ReportOrderChangedAsync(
        WarehouseTask task,
        OutboundOrder order,
        OrderChangedSnapshot seen,
        OperatorTaskContext context,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var before = SnapshotOf(order).ToDictionary(line => line.OrderLineId);
        var now = clock.UtcNow;
        var summary = seen.Preparable
            ? string.Join(
                "; ",
                seen.Lines.Select(line => before.TryGetValue(line.OrderLineId, out var was)
                        ? was.Quantity == line.Quantity && was.VariantId == line.VariantId ? null : $"{line.OrderLineId}: {was.Quantity} → {line.Quantity}"
                        : $"{line.OrderLineId}: nueva ({line.Quantity})")
                    .Concat(before.Keys.Where(id => seen.Lines.All(line => line.OrderLineId != id)).Select(id => $"{id}: quitada"))
                    .Where(text => text is not null))
            : "El pedido ya no está abierto y sin preparar en Quotations.";
        var note = $"Pedido {order.OrderNumber} cambió (versión {seen.OrderVersion}). {summary}";
        var number = await incidents.NextNumberAsync(task.TenantId, await numberingDay.OfAsync(task.TenantId, now, cancellationToken), cancellationToken);
        var incident = Incident.Report(
            task.TenantId,
            number,
            task.WarehouseId,
            task.OwnerId,
            IncidentType.OrderChanged,
            new IncidentSubject(task.Id, null, null, null, null, null, null, null),
            note.Length > Incident.NoteMaxLength ? note[..Incident.NoteMaxLength] : note,
            null,
            seen.ToJson(),
            [],
            context.MemberId,
            null,
            context.OperationKey,
            occurredAt,
            now);
        incidents.Add(incident);
        return incident;
    }
}
