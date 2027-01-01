using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record ShortTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    decimal QuantityFound,
    Guid? LotId,
    string IncidentType,
    string? Note,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<Guid>? PhotoFileIds,
    IReadOnlyList<string>? Serials = null) : ICommand<TaskDto>
{
    public static ShortTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, ShortTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un tipo ausente llega null: se vuelve vacío para que lo atrape el validador.
        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.QuantityFound,
            request.LotId,
            request.IncidentType ?? string.Empty,
            request.Note?.Trim(),
            request.OccurredAt,
            request.DeviceId?.Trim() ?? string.Empty,
            request.PhotoFileIds,
            request.Serials.Trimmed());
    }
}

/// <summary>Que la cantidad sea menor que lo que falta, la ventana y el piso de <c>OccurredAt</c> y qué tipos admite la tarea los
/// decide el dominio, que ve la línea y la tarea.</summary>
public sealed class ShortTaskLineValidator : AbstractValidator<ShortTaskLineCommand>
{
    public ShortTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.QuantityFound).GreaterThanOrEqualTo(0m).FitsQuantityColumn();
        RuleFor(command => command.IncidentType)
            .Must(type => Enum.GetNames<IncidentType>().Contains(type, StringComparer.Ordinal))
            .WithMessage($"The incident type is one of: {string.Join(", ", Enum.GetNames<IncidentType>())}.");
        RuleFor(command => command.Note)
            .Must(note => note is null || note.Trim().Length <= Incident.NoteMaxLength)
            .WithMessage($"The note has at most {Incident.NoteMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("La nota tiene un carácter no válido.");
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.Serials).MustBeSerials();
    }
}

/// <summary>
/// El operario no encontró todo lo que faltaba de una línea (spec 2026-11-26 §6.8 y §8.4). Confirma lo encontrado hacia el destino
/// planeado, cierra la línea como <c>Short</c> y deja la novedad en la misma transacción y con la misma <c>Idempotency-Key</c>. Ruta
/// IK. Nunca ajusta stock (DA-18): la diferencia la propone el conteo. En un <c>Putaway</c> declara <c>QtyMismatch</c> con esta misma
/// semántica (spec T4 §5.5, D-3): lo encontrado va al bin planeado, estado <c>Available</c>, y el <c>Count</c> de la clave del muelle
/// (<c>line.FromLocationId</c>, <c>Received</c>) verifica la diferencia. Mismo orden de bloqueos que <c>confirm</c>, con la numeración
/// de novedades antes del ledger.
/// <para>T4b §5.6 (D-4): en una línea de placa sólo cabe <c>QtyMismatch</c> con <c>quantityFound = 0</c> (si no, 422
/// <c>wms.task.invalid_transition</c>): desarma la placa en el muelle, deja la novedad con la placa (sin <c>Count</c>) y genera un <c>Putaway</c>
/// suelto por clave. Orden de bloqueos: operario → tarea → <c>incident-seq</c> → <c>task-seq</c> → placa → saldos.</para>
/// </summary>
public sealed class ShortTaskLineHandler(
    OperatorLineRunner runner,
    TaskIncidentRecorder recorder,
    IInventoryLedger ledger,
    ILotRepository lots,
    IValidator<ShortTaskLineCommand> validator,
    HandlingLocations handling,
    IOutboundOrderRepository outboundOrders,
    PickReleases pickReleases,
    OutboundAllocator allocator,
    OutboundPackPlanner packPlanner,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IWarehouseRepository warehouses,
    IHandlingUnitRepository units,
    HandlingUnitPutawayMover handlingUnitMover,
    PutawayTaskGenerator putaway,
    SerialResolver serials)
    : ICommandHandler<ShortTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(ShortTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;
        var type = Enum.Parse<IncidentType>(command.IncidentType);

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId,
                command.TaskId,
                command.LineId,
                command.LeaseToken,
                command.DeviceId,
                occurredAt,
                "short",
                command,
                command.QuantityFound),
            (context, ct) => ApplyAsync(command, type, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        ShortTaskLineCommand command,
        IncidentType type,
        DateTimeOffset occurredAt,
        OperatorLineContext context,
        CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);

        // Una línea de conteo no declara faltante: se cuenta. Antes que el tipo de novedad, que tampoco admite un Count.
        // T7 §5.7 (D-23): una placa que no aparece en el alistamiento no es un faltante en T7; el supervisor cancela la línea o la busca.
        if (TaskTypePolicy.ConfirmsByCount(task.Type) || task.Type == WarehouseTaskType.Stage)
        {
            throw new TaskTransitionException(task.Status.ToString(), "short-line");
        }

        if (task.Type == WarehouseTaskType.Pack)
        {
            await ShortPackAsync(command, type, occurredAt, context, cancellationToken);
            return;
        }

        if (task.Type == WarehouseTaskType.Putaway && line.IsHandlingUnitLine)
        {
            await BreakHandlingUnitAsync(command, type, occurredAt, context, cancellationToken);
            return;
        }

        // Lo encontrado va al destino planeado: sin él (un Putaway sin sugerencias) no hay a dónde llevarlo. 422 con la salida (DA-41) y no
        // un 500 por la excepción de más abajo; va antes del tipo de novedad porque no depende de él. En dos pasos (T6 §5.5.2, V-19) lo
        // encontrado se toma: va a HANDLING, no a un destino.
        var twoStep = TaskTypePolicy.IsTwoStep(task.Type);
        if (command.QuantityFound > 0 && line.ToLocationId is null && !twoStep)
        {
            // T8 §5.4: el faltante de un CrossDock no mueve nada; lo que sí estaba se confirma antes en la estación.
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid,
                task.Type == WarehouseTaskType.CrossDock
                    ? "Confirma primero lo que llevaste a la estación de empaque y declara el faltante con 0."
                    : "Esta línea no tiene un destino sugerido. Confirma primero lo que dejaste en el bin con motivo y declara el faltante con 0.");
        }

        if (!IncidentCatalog.DeclarableOnShort(task.Type.ToString()).Contains(type))
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentTypeNotAllowed, "Ese tipo de novedad no se declara en una tarea de este tipo.");
        }

        // Sin nada encontrado no se escaneó ningún lote: no hay con qué comparar el de la línea, que es el que queda en la novedad.
        if (line.LotId is { } planned && command.LotId != planned.Value && (command.QuantityFound > 0 || command.LotId is not null))
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        // Con cero encontrado no hay llamada al ledger que atrape un lote ajeno, y la FK de la novedad al lote no mira el tenant.
        if (line.LotId is null && command.LotId is { } scanned)
        {
            await TaskLotRules.EnsureLotAsync(
                lots, command.TenantId, task.OwnerId.Value, line.RequireVariant(), scanned, cancellationToken);
        }

        // En dos pasos lo encontrado entra a HANDLING con la clave de la línea, la que la entrega va a sacar (la línea no guarda otro lote).
        if (twoStep && line.LotId is null && command.LotId is not null && command.QuantityFound > 0)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var lot = line.LotId?.Value ?? command.LotId;
        var from = new StockKey(task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), lot, line.StockStatus, line.HandlingUnitId);

        var expected = line.Remaining;
        task.ShortLine(
            member, command.LeaseToken, command.DeviceId, line.Id, command.QuantityFound, context.Now, occurredAt, context.MemberIsBusy);

        // Spec serie §6.2 y §6.4: las series son las de lo encontrado, desde el origen de la línea; sin nada encontrado no se escanea ninguna.
        // Se resuelven después de la transición y antes de numerar, sin bloqueo, para responder temprano con el texto que falló.
        IReadOnlyList<Guid> serialUnitIds = command.QuantityFound > 0m || command.Serials is { Count: > 0 }
            ? await serials.ResolveAsync(command.TenantId, from, command.QuantityFound, command.Serials, cancellationToken)
            : [];

        // La numeración toma un lock: antes que los saldos que toca el ledger.
        await recorder.ReportFromLineAsync(
            task,
            line,
            type,
            expected,
            command.QuantityFound,
            lot is { } lotId ? new LotId(lotId) : null,
            command.Note,
            command.PhotoFileIds,
            member,
            command.DeviceId,
            context.OperationKey,
            occurredAt,
            context.Now,
            cancellationToken);

        var order = twoStep && task.SourceType == TaskSourceType.OutboundOrder && task.SourceId is { } outboundOrderId
            ? await outboundOrders.GetAsync(command.TenantId, outboundOrderId, cancellationToken)
            : null;
        if (command.QuantityFound > 0)
        {
            await TakeWhatWasFoundAsync(command, occurredAt, context, from, twoStep, serialUnitIds, cancellationToken);
        }

        if (order is { Status: not OutboundOrderStatus.Cancelled })
        {
            await ReallocateAsync(command, context, order, cancellationToken);
        }

        // T7 §5.10 paso 5 y §6.2: en la línea «traer» de una Exchange (la que lleva la asignación de A) lo que no estaba se suelta y se re-asigna como
        // el faltante de un Pick; el repick llega al mismo Pack.
        if (task.Type == WarehouseTaskType.Exchange
            && line.ReservationId is not null
            && task.SourceType == TaskSourceType.OutboundOrder
            && task.SourceId is { } exchangeOrderId
            && await outboundOrders.GetAsync(command.TenantId, exchangeOrderId, cancellationToken) is { Status: not OutboundOrderStatus.Cancelled } exchangeOrder)
        {
            await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
            var releases = await ExchangeRules.ReleaseUnbroughtAsync(reservations, demandReservations, exchangeOrder, line, cancellationToken);
            var allocated = await allocator.AllocateAsync(
                exchangeOrder, new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()), cancellationToken, releases);
            await packPlanner.SyncAsync(exchangeOrder, context.Now, cancellationToken);
            if (allocated > 0m)
            {
                AuditAllocated(command, exchangeOrder, allocated, context.Now);
            }
        }
    }

    // T4b §5.6 (D-4): la placa no coincide con lo que muestra la app, o no aparece. Se lee su contenido sin candado para fallar antes de numerar y
    // para armar los Putaway sueltos (task-seq va antes que la placa); bajo el candado de la placa se exige el mismo contenido.
    private async Task BreakHandlingUnitAsync(
        ShortTaskLineCommand command, IncidentType type, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        if (type != IncidentType.QtyMismatch || command.QuantityFound != 0m)
        {
            throw new TaskTransitionException(line.Status.ToString(), "short-line");
        }

        var unitId = line.HandlingUnitId!.Value;
        var dock = line.FromLocationId;
        var unit = await units.FindAsync(command.TenantId, unitId, cancellationToken);
        var contents = await units.ListContentsByStatusAsync(command.TenantId, [unitId], cancellationToken);
        if (unit is null
            || !HandlingUnitPutawayReadiness.IsAtDock(unit.Status, unit.CurrentLocationId, dock.Value)
            || !HandlingUnitPutawayReadiness.HoldsOnlyReceived(contents.Select(content => (content.Status, content.Quantity))))
        {
            throw HandlingUnitPutawayReadiness.NotReady();
        }

        var expected = line.Remaining;
        task.ShortLine(member, command.LeaseToken, command.DeviceId, line.Id, 0m, context.Now, occurredAt, context.MemberIsBusy);

        var subject = new IncidentSubject(task.Id, line.Id, dock, null, null, StockStatus.Received, expected, 0m, HandlingUnitId: unitId);
        var incident = await recorder.ReportAsync(
            task,
            subject,
            IncidentType.QtyMismatch,
            command.Note,
            command.PhotoFileIds,
            member,
            command.DeviceId,
            context.OperationKey,
            occurredAt,
            context.Now,
            cancellationToken);

        var keys = contents.Where(content => content.Quantity != 0m).ToList();
        await putaway.CreateAsync(
            command.TenantId,
            task.WarehouseId.Value,
            task.OwnerId.Value,
            dock,
            [.. keys.Select(content => new PutawayLine(content.VariantId, content.LotId is { } lot ? new LotId(lot) : null, content.Quantity))],
            new PutawaySource(TaskSourceType.Incident, incident.Id),
            context.Now,
            cancellationToken);

        var locked = await handlingUnitMover.LockReadyAsync(command.TenantId, unitId, dock.Value, cancellationToken);
        if (!SameContents(locked.Contents, keys))
        {
            throw HandlingUnitPutawayReadiness.NotReady();
        }

        await handlingUnitMover.BreakAtDockAsync(
            command.TenantId,
            task.OwnerId.Value,
            locked,
            new LedgerDocument("Task", task.Id, line.Id),
            occurredAt,
            new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
            context.OperationKey,
            cancellationToken);
    }

    private static bool SameContents(IReadOnlyList<HandlingUnitStatusContent> locked, IReadOnlyList<HandlingUnitStatusContent> planned) =>
        locked.Where(content => content.Quantity != 0m)
            .Select(content => (content.VariantId, content.LotId, content.Status, content.Quantity))
            .ToHashSet()
            .SetEquals(planned.Select(content => (content.VariantId, content.LotId, content.Status, content.Quantity)));

    // Spec T7 §5.4 paso 5 (D-20, plan V-4 y V-5): lo que falta de la línea de un Pack se suelta en la estación (las filas sueltas de su clave, el
    // resto vuelve a ser demanda y baja lo entregado del pedido), nace la novedad con un Count ciego de la estación y el alocador re-asigna en la
    // única llamada al ledger de la transacción, con lo soltado en el mismo lote: el repick llega como un Pick y, al entregarse, como líneas del
    // mismo Pack. Lo encontrado sin empacar sigue en la estación y el planificador del Pack le da una línea.
    private async Task ShortPackAsync(
        ShortTaskLineCommand command, IncidentType type, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        if (!IncidentCatalog.DeclarableOnShort(task.Type.ToString()).Contains(type))
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentTypeNotAllowed, "Ese tipo de novedad no se declara en una tarea de este tipo.");
        }

        if (command.LotId is { } scanned && line.LotId is { } planned && scanned != planned.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var expected = line.Remaining;
        var confirmed = line.QuantityConfirmed;
        var missing = task.ShortPackLine(
            member, command.LeaseToken, command.DeviceId, line.Id, command.QuantityFound, context.Now, occurredAt, context.MemberIsBusy);

        // La numeración toma un lock: antes que los saldos que toca el ledger.
        await recorder.ReportFromLineAsync(
            task,
            line,
            type,
            expected,
            command.QuantityFound - confirmed,
            line.LotId,
            command.Note,
            command.PhotoFileIds,
            member,
            command.DeviceId,
            context.OperationKey,
            occurredAt,
            context.Now,
            cancellationToken);

        var order = await PackRules.RequireOrderAsync(outboundOrders, task, cancellationToken);
        if (order.Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        var releases = await ReleaseFromStationAsync(order, line, missing, cancellationToken);
        var allocated = await allocator.AllocateAsync(
            order, new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()), cancellationToken, releases);
        await packPlanner.SyncAsync(order, context.Now, cancellationToken);
        if (allocated > 0m)
        {
            AuditAllocated(command, order, allocated, context.Now);
        }
    }

    // Las filas sueltas de la clave de la línea en la estación, hasta lo que falta: la que alcanza entera se cierra; la última, a medias, se parte y
    // se cierra el pedazo que falta. Devuelve lo soltado por clave para el ReservationShift negativo del alocador.
    private async Task<IReadOnlyDictionary<StockKey, decimal>> ReleaseFromStationAsync(
        OutboundOrder order, WarehouseTaskLine line, decimal missing, CancellationToken cancellationToken)
    {
        var open = await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken);
        var rows = open
            .Where(row => row.LocationId == line.FromLocationId.Value
                && row.HandlingUnitId is null
                && row.VariantId == line.VariantId
                && row.LotId == line.LotId)
            .OrderBy(row => row.Id == line.ReservationId ? 0 : 1)
            .ThenBy(row => row.Id)
            .ToList();

        // Riesgo T8 #2: lo que un CrossDock a medias ya dejó en la estación es una fila suelta más de su línea del pedido, pero no cuenta como
        // entregado hasta que cierra (plan V-9), y su fila nace en la recepción, antes que las de un re-pick: el orden por id podía tomarla y soltar
        // más de lo entregado (500). Cada línea del pedido suelta a lo sumo lo que tiene entregado y sin empacar.
        var loose = order.Lines.ToDictionary(
            orderLine => orderLine.OrderLineId,
            orderLine => orderLine.QuantityPicked
                - open.Where(row => row.DemandLineId == orderLine.OrderLineId && row.HandlingUnitId is not null).Sum(row => row.Quantity));
        var left = missing;
        var byOrderLine = new Dictionary<Guid, decimal>();
        foreach (var row in rows)
        {
            if (left <= 0m)
            {
                break;
            }

            var take = Math.Min(Math.Min(left, row.Quantity), loose.GetValueOrDefault(row.DemandLineId!.Value));
            if (take <= 0m)
            {
                continue;
            }

            loose[row.DemandLineId!.Value] -= take;
            var closing = row;
            if (take < row.Quantity)
            {
                closing = row.Split(row.Quantity - take);
                reservations.AddLocated(closing);
            }

            closing.Close();
            byOrderLine[row.DemandLineId!.Value] = byOrderLine.GetValueOrDefault(row.DemandLineId!.Value) + take;
            left -= take;
        }

        if (left > 0m)
        {
            throw new InvalidOperationException(
                $"Pack line {line.Id} misses {missing} but outbound order {order.Id} has only {missing - left} loose in the station.");
        }

        foreach (var (orderLineId, quantity) in byOrderLine)
        {
            await demandReservations.RestoreAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, quantity, cancellationToken);
        }

        order.ReleaseFromPacking(
        [
            .. byOrderLine.Select(pair => new OutboundLineRelease(order.Lines.Single(candidate => candidate.OrderLineId == pair.Key).Id, pair.Value)),
        ]);
        var key = new StockKey(order.OwnerId, line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, StockStatus.Available);
        return new Dictionary<StockKey, decimal> { [key] = missing };
    }

    private void AuditAllocated(ShortTaskLineCommand command, OutboundOrder order, decimal allocated, DateTimeOffset now) =>
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            WmsAuditActions.OutboundAllocated,
            WmsAuditActions.Resources.OutboundOrder,
            order.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderNumber"] = order.OrderNumber,
                ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["status"] = order.Status.ToString(),
            },
            now);

    // T6 §5.8 pasos 5 y 6: lo que la línea no tomó se suelta (la fila del resto en el bin) y el alocador lo pide a otra clave en la segunda llamada
    // al ledger de la transacción, con lo soltado en el mismo lote; el planificador agrega lo nuevo al mismo Pick. Sin otra clave, la línea del
    // pedido queda Short. La re-asignación se audita como la asignación a mano.
    private async Task ReallocateAsync(
        ShortTaskLineCommand command, OperatorLineContext context, OutboundOrder order, CancellationToken cancellationToken)
    {
        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        var releases = await pickReleases.ReleaseUntakenAsync(order, context.Task, [context.Line.Id], cancellationToken);
        var allocated = await allocator.AllocateAsync(
            order, new LedgerActor(context.MemberId, LedgerActorType.Human, command.DeviceId.Trim()), cancellationToken, releases);
        if (allocated > 0m)
        {
            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                WmsAuditActions.OutboundAllocated,
                WmsAuditActions.Resources.OutboundOrder,
                order.Id.ToString(),
                new Dictionary<string, string?>
                {
                    ["orderNumber"] = order.OrderNumber,
                    ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["status"] = order.Status.ToString(),
                },
                context.Now);
        }
    }

    private async Task TakeWhatWasFoundAsync(
        ShortTaskLineCommand command,
        DateTimeOffset occurredAt,
        OperatorLineContext context,
        StockKey from,
        bool twoStep,
        IReadOnlyList<Guid> serialUnitIds,
        CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        var to = twoStep
            ? (await handling.RequireAsync(command.TenantId, task.WarehouseId, cancellationToken)).Value
            : line.ToLocationId?.Value ?? throw new InvalidOperationException($"Line {line.Id} of task {task.Id} has no destination.");
        var entry = new LedgerEntry(
            from,
            new StockKey(from.OwnerId, to, from.VariantId, from.LotId, await ExchangeRules.DestinationStatusAsync(warehouses, task, line, to, cancellationToken)),
            command.QuantityFound,
            null,
            TaskTypePolicy.MovementReasonOf(task.Type),
            new LedgerDocument("Task", task.Id, line.Id),
            occurredAt,
            // La asignación viaja con lo encontrado en toda línea que la tenga: un Replenish o un Pick (V-19).
            carriesReservation: line.ReservationId,
            serialUnitIds: serialUnitIds);
        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        var posting = await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
                [entry]),
            cancellationToken);
        ReplenishReservations.FollowTheRest(task, line, posting);
    }
}
