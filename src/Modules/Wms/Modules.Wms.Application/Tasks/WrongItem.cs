using System.Text.Json;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec T7 §5.10 y §6.1: el empacador escaneó un producto B donde la línea espera A. <c>VariantId</c> es B, resuelto por la app con
/// <c>scannable</c>; <c>LotId</c>, el lote de B si la app lo leyó; <c>ToControl</c> es la «duda»: B vuelve a cuarentena. Ruta IK.</summary>
public sealed record WrongItemTaskLineRequest(
    Guid LeaseToken,
    string? ScannedCode,
    Guid VariantId,
    Guid? LotId,
    decimal Quantity,
    bool ToControl,
    string? Note,
    IReadOnlyList<Guid>? PhotoFileIds,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IIdempotentRequest;

public sealed record WrongItemTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    string ScannedCode,
    Guid VariantId,
    Guid? LotId,
    decimal Quantity,
    bool ToControl,
    string? Note,
    IReadOnlyList<Guid>? PhotoFileIds,
    DateTimeOffset? OccurredAt,
    string DeviceId) : ICommand<TaskDto>
{
    public static WrongItemTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, WrongItemTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.ScannedCode ?? string.Empty,
            request.VariantId,
            request.LotId,
            request.Quantity,
            request.ToControl,
            request.Note?.Trim(),
            request.PhotoFileIds,
            request.OccurredAt,
            request.DeviceId?.Trim() ?? string.Empty);
    }
}

/// <summary>Spec T7 §6.1: <c>scannedCode</c> ≤ 128, <c>quantity</c> en <c>(0, 10^12]</c>, <c>note</c> ≤ 500. Que B no sea A, la cantidad frente a lo que
/// falta y la ventana de <c>occurredAt</c> los deciden la tarea y el ledger.</summary>
public sealed class WrongItemTaskLineValidator : AbstractValidator<WrongItemTaskLineCommand>
{
    public const int ScannedCodeMaxLength = 128;

    public WrongItemTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.ScannedCode)
            .NotEmpty()
            .MaximumLength(ScannedCodeMaxLength)
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("El código escaneado tiene un carácter no válido.");
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Quantity).GreaterThan(0m).FitsQuantityColumn();
        RuleFor(command => command.Note)
            .Must(note => note is null || note.Trim().Length <= Incident.NoteMaxLength)
            .WithMessage($"The note has at most {Incident.NoteMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("La nota tiene un carácter no válido.");
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

/// <summary>Lo que la novedad <c>WrongItemPicked</c> guarda en su <c>RawPayload</c> (spec T7 §5.10, «expected A en note estructurada»): lo esperado, lo
/// escaneado, el empaque de donde nace y el último <c>LineTaken</c> de la línea del <c>Pick</c> (su operario, para el tablero).</summary>
public sealed record WrongItemFacts(
    Guid ExpectedVariantId,
    Guid? ExpectedLotId,
    string ScannedCode,
    Guid PackTaskId,
    Guid PackLineId,
    Guid? PickedBy,
    string? PickedDeviceId,
    DateTimeOffset? PickedAt,
    bool OriginKnown)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static WrongItemFacts? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<WrongItemFacts>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Spec T7 §5.10 (D-17, D-18, D-19): producto equivocado enviado desde picking. En una transacción: la línea del <c>Pick</c> de donde vino A (la que
/// apunta a una de sus filas, o la última que entregó esa variante y lote) y su último <c>LineTaken</c>; la novedad <c>WrongItemPicked</c> ligada a ese
/// <c>Pick</c>; <b>una</b> llamada al ledger que corrige lo que pasó (A de la estación al bin con su asignación; B del bin a la estación, sin asignación);
/// y <b>una</b> <c>Exchange</c> que devuelve B (al bin, o a cuarentena con <c>toControl</c>) y trae A con su asignación. Si el ledger no respalda B en el
/// bin (D-18), sólo vuelve A, la novedad dice «origen desconocido», nacen conteos ciegos de B en el bin y en la estación, y la <c>Exchange</c> sólo trae
/// A. Orden de bloqueos (§7): operario → documento → tarea → <c>count-key</c> → <c>Count</c> → <c>incident-seq</c> → <c>task-seq</c> → saldos. Ruta IK.
/// </summary>
public sealed class WrongItemTaskLineHandler(
    OperatorLineRunner runner,
    TaskIncidentRecorder recorder,
    IIncidentRepository incidents,
    IWarehouseTaskRepository tasks,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IWarehouseRepository warehouses,
    IStockReadQueries stockQueries,
    ILotRepository lots,
    IWmsCatalogReader catalog,
    IInventoryLedger ledger,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay,
    IValidator<WrongItemTaskLineCommand> validator)
    : ICommandHandler<WrongItemTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(WrongItemTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId,
                command.TaskId,
                command.LineId,
                command.LeaseToken,
                command.DeviceId,
                occurredAt,
                "wrong-item",
                command,
                command.Quantity),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        WrongItemTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        if (task.Type != WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(task.Status.ToString(), "wrong-item");
        }

        var expected = line.RequireVariant();
        if (command.VariantId == expected)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskNotAWrongItem, "Ese es el producto de la línea: empácalo.");
        }

        // Como POST /incidents (ReportIncidentHandler): lo escaneado tiene que ser una variante del catálogo del tenant. Antes de tocar nada: una de
        // otro tenant o inexistente no deja novedad, conteo, Exchange ni movimiento.
        if ((await catalog.GetVariantsAsync(command.TenantId, [command.VariantId], cancellationToken)).Count == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.ProfileVariantUnknown, $"Variant '{command.VariantId}' is not known to the catalog.");
        }

        var order = await PackRules.RequireOrderAsync(outboundOrders, task, cancellationToken);
        var station = line.FromLocationId;
        var loose = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.LocationId == station.Value && row.HandlingUnitId is null && row.VariantId == expected && row.LotId == line.LotId)
            .ToList();
        if (command.Quantity > Math.Min(line.Remaining, loose.Sum(row => row.Quantity)))
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskQuantityExceedsRemaining, "La cantidad supera lo que hay por empacar de la línea en la estación.");
        }

        var (pick, pickLine) = await SourcePickAsync(order, line, loose, cancellationToken);
        var bin = pickLine.FromLocationId;
        var take = await tasks.FindLastTakeAsync(task.TenantId, pick.Id, pickLine.Id, cancellationToken);
        if (command.LotId is { } scannedLot)
        {
            await TaskLotRules.EnsureLotAsync(lots, task.TenantId, task.OwnerId.Value, command.VariantId, scannedLot, cancellationToken);
        }

        var warehouse = await warehouses.GetAsync(task.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var returnTo = command.ToControl ? QuarantineOf(warehouse) : bin;
        // D-18: sin bloquear (los saldos van al final del orden); si otro lo toma entre la lectura y el ledger, el ledger responde su 422.
        var originKnown = await BackedAsync(task, bin, command.VariantId, command.LotId, command.Quantity, cancellationToken);

        task.ReportWrongItem(
            member, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, context.Now, occurredAt, context.MemberIsBusy);

        // count-key y el Count abierto antes de incident-seq; en orden de ubicación, para que dos novedades no se crucen.
        var counts = new List<TaskIncidentRecorder.VerificationTarget>();
        if (!originKnown)
        {
            foreach (var location in new[] { bin, station }.OrderBy(location => location.Value))
            {
                if (await recorder.LockCountTargetAsync(
                        task.TenantId, task.WarehouseId.Value, task.OwnerId.Value, location.Value, command.VariantId, command.LotId,
                        StockStatus.Available, cancellationToken) is { } target)
                {
                    counts.Add(target);
                }
            }
        }

        var incident = await ReportAsync(command, context, occurredAt, task, line, pick, pickLine, take, originKnown, cancellationToken);
        if (counts.Find(target => target.LocationId == bin.Value) is { } binCount)
        {
            await recorder.LinkVerificationAsync(incident, binCount, context.Now, cancellationToken);
            await unitOfWork.FlushAsync(cancellationToken);
        }

        if (counts.Find(target => target.LocationId == station.Value) is { } stationCount)
        {
            await recorder.OpenRecountAsync(incident, stationCount, context.Now, cancellationToken);
            await unitOfWork.FlushAsync(cancellationToken);
        }

        var rows = await PackRules.RowsAsync(reservations, order, line, null, command.Quantity, cancellationToken);
        var exchangeLines = new List<WarehouseTaskLine>();
        if (originKnown)
        {
            exchangeLines.Add(WarehouseTaskLine.Create(
                command.VariantId, command.LotId is { } lot ? new LotId(lot) : null, StockStatus.Available, station, returnTo, command.Quantity));
        }

        exchangeLines.AddRange(rows.Select(item => WarehouseTaskLine.Create(
            expected, line.LotId, StockStatus.Available, bin, station, item.Quantity, item.Row.Id)));

        // task-seq antes de los saldos (§7).
        var number = await tasks.NextNumberAsync(
            task.TenantId, await numberingDay.OfAsync(task.TenantId, context.Now, cancellationToken), cancellationToken);
        var exchange = WarehouseTask.CreateExchange(
            task.TenantId, number, task.WarehouseId, task.OwnerId, exchangeLines, order.Id, order.DueAt, context.Now);
        tasks.Add(exchange);
        incident.LinkFollowUp(exchange.Id);

        var owner = task.OwnerId.Value;
        var document = new LedgerDocument("Task", task.Id, line.Id);
        var reason = TaskTypePolicy.MovementReasonOf(WarehouseTaskType.Exchange);
        var entries = rows
            .Select(item => new LedgerEntry(
                new StockKey(owner, station.Value, expected, line.LotId?.Value, StockStatus.Available),
                new StockKey(owner, bin.Value, expected, line.LotId?.Value, StockStatus.Available),
                item.Quantity,
                null,
                reason,
                document,
                occurredAt,
                carriesReservation: item.Row.Id))
            .ToList();
        if (originKnown)
        {
            entries.Add(new LedgerEntry(
                new StockKey(owner, bin.Value, command.VariantId, command.LotId, StockStatus.Available),
                new StockKey(owner, station.Value, command.VariantId, command.LotId, StockStatus.Available),
                command.Quantity,
                null,
                reason,
                document,
                occurredAt));
        }

        var posting = await ledger.PostAsync(
            new LedgerBatch(
                task.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
                entries),
            cancellationToken);
        ReplenishReservations.FollowTheRest(task, line, posting);
    }

    // §5.10 paso 1, sin columna nueva (T6 §5.12): la línea de un Pick del pedido que apunta a una de las filas de A en la estación (la fila conserva su
    // id al viajar); si ninguna (una toma parcial hizo que la línea siguiera al resto del bin), la última que entregó esa variante y ese lote.
    private async Task<(WarehouseTask Pick, WarehouseTaskLine Line)> SourcePickAsync(
        OutboundOrder order, WarehouseTaskLine packLine, IReadOnlyList<Reservation> loose, CancellationToken cancellationToken)
    {
        var rowIds = loose.Select(row => row.Id).Append(packLine.ReservationId ?? Guid.Empty).ToHashSet();
        var candidates = (await tasks.ListOfOrderAsync(order.TenantId, order.Id, WarehouseTaskType.Pick, cancellationToken))
            .SelectMany(pick => pick.Lines.Select(line => (Pick: pick, Line: line)))
            .Where(pair => pair.Line.VariantId == packLine.VariantId
                && (packLine.LotId is null || pair.Line.LotId is null || pair.Line.LotId == packLine.LotId)
                && pair.Line.QuantityConfirmed > 0m)
            .ToList();
        var match = candidates.LastOrDefault(pair => pair.Line.ReservationId is { } reservation && rowIds.Contains(reservation));
        if (match.Pick is null)
        {
            match = candidates.LastOrDefault();
        }

        return match.Pick is null
            ? throw new WmsDomainException(
                WmsErrorCodes.TaskLineInvalid, "No encontramos el picking que trajo esta línea: avísale al supervisor.")
            : match;
    }

    // «Pasando por control» (§5.10): la ubicación de cuarentena física y activa de la bodega. La tabla de políticas (§5.4) deja el destino de rol
    // Quarantine en estado Quarantine. Sin una, no hay a dónde mandarlo.
    private static LocationId QuarantineOf(Warehouse warehouse) =>
        warehouse.Locations
            .Where(location => location.Role == LocationRole.Quarantine && !location.IsVirtual && location.Status == LocationStatus.Active)
            .OrderBy(location => location.Path, StringComparer.Ordinal)
            .Select(location => (LocationId?)location.Id)
            .FirstOrDefault()
        ?? throw new WmsDomainException(
            WmsErrorCodes.TaskLocationInvalid, "La bodega no tiene una ubicación de cuarentena activa para mandar el producto a control.");

    // D-18: si lo libre de B en el bin del pick (esa clave exacta, el lote nulo es «sin lote») alcanza para moverlo a la estación.
    private async Task<bool> BackedAsync(
        WarehouseTask task, LocationId bin, Guid variant, Guid? lot, decimal quantity, CancellationToken cancellationToken)
    {
        var found = await stockQueries.SearchAsync(
            new StockFilter(
                task.TenantId, task.WarehouseId.Value, task.OwnerId.Value, variant, bin.Value, lot, StockStatus.Available, false, false,
                null, 0, 100),
            cancellationToken);
        return found.Rows
            .Where(row => row.LotId == lot && row.Status == nameof(StockStatus.Available))
            .Sum(row => row.Available) >= quantity;
    }

    private async Task<Incident> ReportAsync(
        WrongItemTaskLineCommand command,
        OperatorLineContext context,
        DateTimeOffset occurredAt,
        WarehouseTask pack,
        WarehouseTaskLine line,
        WarehouseTask pick,
        WarehouseTaskLine pickLine,
        TaskLineTake? take,
        bool originKnown,
        CancellationToken cancellationToken)
    {
        var evidence = await recorder.ResolveEvidenceAsync(pack.TenantId, command.PhotoFileIds, cancellationToken);
        var facts = new WrongItemFacts(
            line.RequireVariant(), line.LotId?.Value, command.ScannedCode.Trim(), pack.Id, line.Id, take?.MemberId, take?.DeviceId,
            take?.OccurredAt, originKnown);
        var summary = $"Esperado {line.RequireVariant()}{(line.LotId is { } lot ? $" (lote {lot.Value})" : string.Empty)}; "
            + $"escaneado {facts.ScannedCode}; empaque {pack.Number}, picking {pick.Number}."
            + (originKnown ? string.Empty : " Origen de lo equivocado desconocido: el ledger no lo respalda en el bin del pick.");
        var note = string.IsNullOrWhiteSpace(command.Note) ? summary : $"{summary} {command.Note.Trim()}";
        var number = await incidents.NextNumberAsync(
            pack.TenantId, await numberingDay.OfAsync(pack.TenantId, context.Now, cancellationToken), cancellationToken);
        var incident = Incident.Report(
            pack.TenantId,
            number,
            pack.WarehouseId,
            pack.OwnerId,
            IncidentType.WrongItemPicked,
            new IncidentSubject(
                pick.Id, pickLine.Id, pickLine.FromLocationId, command.VariantId, command.LotId is { } scanned ? new LotId(scanned) : null,
                StockStatus.Available, null, command.Quantity),
            note.Length > Incident.NoteMaxLength ? note[..Incident.NoteMaxLength] : note,
            null,
            facts.ToJson(),
            evidence,
            context.MemberId,
            command.DeviceId,
            context.OperationKey,
            occurredAt,
            context.Now);
        incidents.Add(incident);
        return incident;
    }
}
