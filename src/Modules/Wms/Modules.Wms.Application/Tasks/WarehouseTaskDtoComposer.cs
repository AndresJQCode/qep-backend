using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma los DTO de tareas: los códigos de ubicación salen sólo de las ubicaciones que las líneas nombran (sin la bodega
/// entera ni rastreo: la confirmación compone con la tarea y los saldos bloqueados), el producto de Catalog, la unidad base del
/// perfil, el código del lote de los lotes y los nombres de las personas de Tenancy. Las lecturas van a la base: lo que la transacción acaba
/// de crear tiene que estar enviado (<see cref="IWmsUnitOfWork.FlushAsync"/>) antes de componer.</summary>
public sealed class WarehouseTaskDtoComposer(
    IExecutionContext executionContext,
    IWarehouseRepository warehouses,
    IWmsCatalogReader catalog,
    ILotRepository lots,
    IVariantProfileRepository profiles,
    IWmsMemberDirectory members,
    IClock clock,
    IPutawayCandidateReader putawayCandidates,
    IOutboundOrderRepository outboundOrders,
    IHandlingUnitRepository handlingUnits,
    HandlingUnitDtoComposer handlingUnitComposer,
    PackFinishReader packFinish,
    ISerialUnitRepository serialUnits,
    IReceiptRepository receipts)
{
    private const string UnknownName = "Sin nombre";

    /// <param name="viewerMemberId">Quién va a leer la respuesta: sólo si es quien tiene la tarea recibe el token del reclamo.</param>
    public async Task<TaskDto> ComposeAsync(
        WarehouseTask task, Guid? viewerMemberId, bool withEvents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);

        var codes = await warehouses.FindLocationCodesAsync(
            task.TenantId, [.. task.Lines.SelectMany(LocationsOf).Distinct()], cancellationToken);
        // T7 §5.7: la línea de un Stage no tiene variante (mueve una placa).
        var variantIds = task.Lines.Where(line => line.VariantId is not null).Select(line => line.VariantId!.Value).Distinct().ToList();
        var variants = (await catalog.GetVariantsAsync(task.TenantId, variantIds, cancellationToken))
            .ToDictionary(variant => variant.VariantId);
        var profileList = await profiles.ListAsync(task.TenantId, variantIds, cancellationToken);
        var baseUoms = profileList.ToDictionary(profile => profile.VariantId, profile => profile.BaseUom.Value);
        var trackings = profileList.ToDictionary(profile => profile.VariantId, profile => profile.Tracking.ToString());
        var suggestions = await SuggestionsAsync(task, profileList, codes, cancellationToken);
        var lotIds = task.Lines.Where(line => line.LotId is not null).Select(line => line.LotId!.Value.Value).Distinct().ToList();
        var lotsById = await lots.GetManyAsync(task.TenantId, lotIds, cancellationToken);
        // Spec serie §6.4: sólo un Pick con algo en la mano tiene series en la mano (la consulta no corre en los demás).
        var serialsInHand = task.Type == WarehouseTaskType.Pick && task.QuantityInHand > 0m
                && trackings.ContainsValue(nameof(Domain.Inventory.TrackingPolicy.Serial))
            ? (await serialUnits.ListInHandAsync(task.TenantId, task.Id, cancellationToken))
                .Where(serial => serial.LineId is not null)
                .GroupBy(serial => serial.LineId!.Value)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(serial => serial.Serial)])
            : new Dictionary<Guid, IReadOnlyList<string>>();

        // La historia sigue el orden del servidor (RecordedAt); cada evento conserva su OccurredAt. Los hechos de una transacción
        // comparten fecha y un UUID v7 no ordena dentro del mismo milisegundo: dentro de una fecha manda el tipo, que el enum declara
        // en orden causal.
        IReadOnlyList<WarehouseTaskEvent> history = withEvents
            ? [.. task.Events.OrderBy(value => value.RecordedAt).ThenBy(value => value.Kind).ThenBy(value => value.Id)]
            : [];
        var names = await NamesAsync(
            task.TenantId,
            MembersOf(task).Concat(history.Where(value => value.MemberId is not null).Select(value => value.MemberId!.Value)),
            cancellationToken);
        var sourceNumbers = await SourceNumbersAsync(task.TenantId, [task], cancellationToken);
        var summary = ToSummary(task, codes, names, clock.UtcNow, AllowedActionsOf(task), sourceNumbers);
        var inProgress = task.Status == WarehouseTaskStatus.InProgress;
        var (orderChanged, blockers) = await PackFinishOfAsync(task, cancellationToken);

        return new TaskDto(
            summary.Id,
            summary.Number,
            summary.Type,
            summary.Status,
            summary.WarehouseId,
            summary.OwnerId,
            summary.Priority,
            summary.Urgent,
            summary.EffectivePriority,
            summary.DueAt,
            summary.ReleasedAt,
            summary.AssignedMemberId,
            summary.AssignedMemberName,
            summary.ClaimedByMemberId,
            summary.ClaimedByMemberName,
            summary.LineCount,
            summary.OpenLineCount,
            summary.FirstFromLocationCode,
            summary.LastActivityAt,
            summary.Version,
            task.SourceType.ToString(),
            task.SourceId,
            task.Note,
            inProgress && viewerMemberId is not null && task.ClaimedByMemberId == viewerMemberId ? task.LeaseToken : null,
            inProgress ? task.LeaseExpiresAt : null,
            [.. task.Lines.OrderBy(line => line.Position).Select(line =>
            {
                var variant = line.VariantId is { } variantId ? variants.GetValueOrDefault(variantId) : null;
                return new TaskLineDto(
                    line.Id,
                    line.Position,
                    line.VariantId,
                    variant?.Code ?? string.Empty,
                    variant?.ProductName ?? string.Empty,
                    line.LotId?.Value,
                    line.LotId is { } lotId ? lotsById.GetValueOrDefault(lotId.Value)?.Code : null,
                    line.StockStatus.ToString(),
                    line.FromLocationId.Value,
                    CodeOf(codes, line.FromLocationId),
                    line.ToLocationId?.Value,
                    line.ToLocationId is { } to ? CodeOf(codes, to) : null,
                    line.QuantityPlanned,
                    line.QuantityConfirmed,
                    line.Remaining,
                    line.Status.ToString(),
                    (line.VariantId is { } uomVariant ? baseUoms.GetValueOrDefault(uomVariant) : null) ?? string.Empty,
                    // Sólo lo que el operario contó; lo esperado nunca viaja (DA-39). Un Count muestra planeado y faltante en cero.
                    line.QuantityCounted,
                    suggestions.GetValueOrDefault(line.Id) ?? [],
                    line.QuantityTaken,
                    line.InHand,
                    task.Type == WarehouseTaskType.Pack ? line.QuantityConfirmed : 0m,
                    line.HandlingUnitId,
                    line.HandlingUnitId is { } unitId ? Domain.Inventory.HandlingUnit.CodeOf(unitId) : null,
                    (line.VariantId is { } trackedVariant ? trackings.GetValueOrDefault(trackedVariant) : null)
                        ?? nameof(Domain.Inventory.TrackingPolicy.None),
                    serialsInHand.GetValueOrDefault(line.Id) ?? []);
            })],
            [.. history.Select(value => new TaskEventDto(
                value.Kind.ToString(),
                value.MemberId,
                NameOf(names, value.MemberId),
                value.DeviceId,
                value.LineId,
                value.Quantity,
                value.Detail,
                value.OccurredAt))],
            summary.AllowedActions,
            summary.BlockedReason,
            task.Status == WarehouseTaskStatus.Assigned ? task.OfferExpiresAt : null,
            summary.QuantityInHand,
            await DeliveryKindOfAsync(task, cancellationToken),
            await HandlingUnitsOfAsync(task, cancellationToken),
            orderChanged,
            task.Type == WarehouseTaskType.Pack && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
                && blockers.Count == 0,
            blockers,
            summary.SourceNumber);
    }

    /// <summary>T7 §6.3: en un <c>Pack</c> abierto, el aviso temprano de que Quotations cambió el pedido y lo que falta para terminar (los mismos
    /// códigos que respondería <c>finish</c>, salvo la lectura de Quotations, que es suya).</summary>
    private async Task<(bool OrderChanged, IReadOnlyList<string> Blockers)> PackFinishOfAsync(
        WarehouseTask task, CancellationToken cancellationToken)
    {
        if (task.Type != WarehouseTaskType.Pack || task.SourceId is not { } outboundOrderId
            || task.Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled
            || await outboundOrders.FindUntrackedAsync(task.TenantId, outboundOrderId, cancellationToken) is not { } order)
        {
            return (false, []);
        }

        var state = await packFinish.ReadAsync(task, order, cancellationToken);
        return (order.SourceChanged, state.Blockers());
    }

    /// <summary>T7 §6.3: las placas vivas (no <c>Closed</c>) del pedido de un <c>Pack</c> o un <c>Stage</c>, con su contenido. Vacío en cualquier otro
    /// tipo.</summary>
    private async Task<IReadOnlyList<HandlingUnitDto>> HandlingUnitsOfAsync(WarehouseTask task, CancellationToken cancellationToken)
    {
        // T4b §7: la placa de un Putaway de placa, con su contenido por estado (en cualquier estado: ya almacenada queda Closed y vacía).
        if (task.Type == WarehouseTaskType.Putaway)
        {
            var unitIds = task.Lines.Where(line => line.IsHandlingUnitLine).Select(line => line.HandlingUnitId!.Value).Distinct().ToList();
            var placas = new List<Domain.Inventory.HandlingUnit>(unitIds.Count);
            foreach (var unitId in unitIds)
            {
                if (await handlingUnits.FindAsync(task.TenantId, unitId, cancellationToken) is { } placa)
                {
                    placas.Add(placa);
                }
            }

            return await handlingUnitComposer.ComposeAsync(task.TenantId, placas, null, cancellationToken);
        }

        if (task.Type is not (WarehouseTaskType.Pack or WarehouseTaskType.Stage) || task.SourceId is not { } outboundOrderId)
        {
            return [];
        }

        var live = (await handlingUnits.ListBySourceAsync(task.TenantId, HandlingUnitSources.OutboundOrder, outboundOrderId, cancellationToken))
            .Where(unit => unit.Status != Domain.Inventory.HandlingUnitStatus.Closed)
            .ToList();
        var order = live.Count == 0 ? null : await outboundOrders.FindUntrackedAsync(task.TenantId, outboundOrderId, cancellationToken);
        return await handlingUnitComposer.ComposeAsync(task.TenantId, live, order?.OrderNumber, cancellationToken);
    }

    /// <summary>T6 §6.3 y §5.9: a qué clase de ubicación se entrega un tipo de dos pasos. Un <c>Pick</c> entrega en empaque, salvo que su
    /// pedido de salida se haya cancelado: entonces lo que tenga en la mano vuelve a un bin de almacenamiento (<c>Storage</c>). Fuera de un
    /// <c>Pick</c>, nada. BFF: la pantalla no sabe qué pedido hay detrás de la tarea ni en qué estado está.</summary>
    private async Task<string?> DeliveryKindOfAsync(WarehouseTask task, CancellationToken cancellationToken)
    {
        if (task.Type != WarehouseTaskType.Pick)
        {
            return null;
        }

        return task.SourceType == TaskSourceType.OutboundOrder
            && task.SourceId is { } outboundOrderId
            && await outboundOrders.FindStatusAsync(task.TenantId, outboundOrderId, cancellationToken) == Domain.Outbound.OutboundOrderStatus.Cancelled
                ? PickDeliveryKind.Storage
                : PickDeliveryKind.Packing;
    }

    // Las sugerencias de una línea abierta de un Putaway, con su motivo. Las ubicaciones se vuelven a leer para decir por qué se
    // sugirieron (el motivo no se guarda: sale de la ocupación y de la clase de ahora); si una ya no es candidata (la bloquearon), se
    // muestra con su código y el motivo por defecto en vez de esconderla: sigue siendo lo que la línea guardó.
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<SuggestedLocationDto>>> SuggestionsAsync(
        WarehouseTask task,
        IReadOnlyList<Modules.Wms.Domain.Warehousing.VariantLogisticsProfile> profileList,
        IReadOnlyDictionary<LocationId, string> codes,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyList<SuggestedLocationDto>>();
        var suggested = task.Lines.Where(line => line.Status == TaskLineStatus.Open && line.SuggestedLocationIds.Count > 0).ToList();
        // T4b §5.3: la línea de placa explica sus sugerencias con el contenido de la placa, no con una variante.
        foreach (var unitLine in suggested.Where(line => line.IsHandlingUnitLine))
        {
            result[unitLine.Id] = await HandlingUnitSuggestionsAsync(task, unitLine, codes, cancellationToken);
        }

        var lines = suggested.Where(line => !line.IsHandlingUnitLine).ToList();
        if (lines.Count == 0)
        {
            return result;
        }

        // Una sola consulta para todas las líneas (antes, una por línea): las claves (variante, lote) y la unión de sus ubicaciones.
        var candidatesByKey = await putawayCandidates.FindForLinesAsync(
            task.TenantId,
            task.WarehouseId.Value,
            task.OwnerId.Value,
            [.. lines.Select(line => new PutawayLineKey(line.RequireVariant(), line.LotId?.Value)).Distinct()],
            [.. lines.SelectMany(line => line.SuggestedLocationIds).Select(location => location.Value).Distinct()],
            cancellationToken);
        foreach (var line in lines)
        {
            var storageClass = profileList.FirstOrDefault(profile => profile.VariantId == line.VariantId)?.StorageClass;
            var wanted = line.SuggestedLocationIds.ToHashSet();
            var found = candidatesByKey[new PutawayLineKey(line.RequireVariant(), line.LotId?.Value)]
                .Where(candidate => wanted.Contains(candidate.Id))
                .ToDictionary(candidate => candidate.Id);
            result[line.Id] =
            [
                .. line.SuggestedLocationIds.Select(location =>
                {
                    var code = CodeOf(codes, location);
                    return found.TryGetValue(location, out var candidate)
                        ? new SuggestedLocationDto(
                            location.Value, candidate.Code, candidate.Path, PutawayRanker.ReasonOf(candidate, storageClass).ToString())
                        : new SuggestedLocationDto(location.Value, code, code, PutawayReason.Default.ToString());
                }),
            ];
        }

        return result;
    }

    // T4b §5.3: el motivo de cada ubicación guardada para la placa, con las claves Received de su contenido y las clases de sus variantes. Una que
    // ya no es candidata se muestra con el motivo por defecto, como en las líneas sueltas.
    private async Task<IReadOnlyList<SuggestedLocationDto>> HandlingUnitSuggestionsAsync(
        WarehouseTask task, WarehouseTaskLine line, IReadOnlyDictionary<LocationId, string> codes, CancellationToken cancellationToken)
    {
        var contents = (await handlingUnits.ListContentsByStatusAsync(task.TenantId, [line.HandlingUnitId!.Value], cancellationToken))
            .Where(content => content.Status == Domain.Inventory.StockStatus.Received && content.Quantity != 0m)
            .ToList();
        var keys = contents.Select(content => new PutawayLineKey(content.VariantId, content.LotId)).Distinct().ToList();
        var byKey = await putawayCandidates.FindForLinesAsync(
            task.TenantId,
            task.WarehouseId.Value,
            task.OwnerId.Value,
            keys,
            [.. line.SuggestedLocationIds.Select(location => location.Value)],
            cancellationToken);
        var variantIds = contents.Select(content => content.VariantId).Distinct().ToList();
        IReadOnlyList<string> classes = variantIds.Count == 0
            ? []
            : [.. (await profiles.ListAsync(task.TenantId, variantIds, cancellationToken))
                .Select(profile => profile.StorageClass)
                .OfType<string>()
                .Where(value => !string.IsNullOrWhiteSpace(value))];
        var merged = PutawayRanker.Merge([.. keys.Select(key => byKey[key])]).ToDictionary(entry => entry.Candidate.Id);

        return
        [
            .. line.SuggestedLocationIds.Select(location =>
            {
                var code = CodeOf(codes, location);
                return merged.TryGetValue(location, out var entry)
                    ? new SuggestedLocationDto(
                        location.Value,
                        entry.Candidate.Code,
                        entry.Candidate.Path,
                        PutawayRanker.ReasonForHandlingUnit(entry.SharedKeys, entry.Candidate, classes).ToString())
                    : new SuggestedLocationDto(location.Value, code, code, PutawayReason.Default.ToString());
            }),
        ];
    }

    public async Task<IReadOnlyList<TaskSummaryDto>> ComposeSummariesAsync(
        Guid tenantId, IReadOnlyList<WarehouseTask> tasks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count == 0)
        {
            return [];
        }

        var codes = await warehouses.FindLocationCodesAsync(
            tenantId,
            [.. tasks.Select(FirstLine).OfType<WarehouseTaskLine>().Select(line => line.FromLocationId).Distinct()],
            cancellationToken);
        var names = await NamesAsync(tenantId, tasks.SelectMany(MembersOf), cancellationToken);
        var now = clock.UtcNow;
        var sourceNumbers = await SourceNumbersAsync(tenantId, tasks, cancellationToken);

        return
        [
            .. tasks.Select(task => ToSummary(task, codes, names, now, AllowedActionsOf(task), sourceNumbers)),
        ];
    }

    // G-7: lo que el estado permite, cruzado con el permiso de supervisar; sin él la pantalla no pinta botones.
    private IReadOnlyList<string> AllowedActionsOf(WarehouseTask task) =>
        executionContext.HasPermission(WmsPermissions.TaskManage) ? WmsActionNames.Of(task.AllowedActions()) : [];

    private static TaskSummaryDto ToSummary(
        WarehouseTask task,
        IReadOnlyDictionary<LocationId, string> codes,
        IReadOnlyDictionary<Guid, string> names,
        DateTimeOffset now,
        IReadOnlyList<string> allowedActions,
        IReadOnlyDictionary<Guid, string> sourceNumbers)
    {
        var claimer = task.Status == WarehouseTaskStatus.InProgress ? task.ClaimedByMemberId : null;
        var first = FirstLine(task);

        return new TaskSummaryDto(
            task.Id,
            task.Number,
            task.Type.ToString(),
            task.Status.ToString(),
            task.WarehouseId.Value,
            task.OwnerId.Value,
            task.Priority,
            task.Urgent,
            TaskPriority.Score(task.Priority, task.Urgent, task.ReleasedAt, task.DueAt, now),
            task.DueAt,
            task.ReleasedAt,
            task.AssignedMemberId,
            NameOf(names, task.AssignedMemberId),
            claimer,
            NameOf(names, claimer),
            task.Lines.Count,
            task.Lines.Count(line => line.Status == TaskLineStatus.Open),
            first is null ? string.Empty : CodeOf(codes, first.FromLocationId),
            task.LastActivityAt,
            task.Version,
            allowedActions,
            task.BlockedReason?.ToString(),
            task.QuantityInHand,
            sourceNumbers.GetValueOrDefault(task.Id));
    }

    /// <summary>BFF: el número legible del documento de origen de cada tarea (id de la tarea → número), para que la app dibuje «Pedido 10233»
    /// sin pedir la ficha del documento. Agrupa los orígenes por tipo y hace a lo sumo una lectura por tipo, sin importar cuántas tareas
    /// compone: los pedidos de salida de las tareas <c>OutboundOrder</c> y los documentos de entrada de las recepciones de las <c>Receipt</c>.
    /// Una novedad o una tarea manual no vienen de un documento y quedan fuera; un documento que no existe o con número en blanco también.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> SourceNumbersAsync(
        Guid tenantId, IReadOnlyList<WarehouseTask> tasks, CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<Guid, string>();
        var outboundIds = SourceIdsOf(tasks, TaskSourceType.OutboundOrder);
        if (outboundIds.Count > 0)
        {
            var found = await outboundOrders.FindOrderNumbersAsync(tenantId, outboundIds, cancellationToken);
            AddNumbers(numbers, tasks, TaskSourceType.OutboundOrder, found);
        }

        var receiptIds = SourceIdsOf(tasks, TaskSourceType.Receipt);
        if (receiptIds.Count > 0)
        {
            var found = await receipts.FindDocumentNumbersAsync(tenantId, receiptIds, cancellationToken);
            AddNumbers(numbers, tasks, TaskSourceType.Receipt, found);
        }

        return numbers;
    }

    private static List<Guid> SourceIdsOf(IReadOnlyList<WarehouseTask> tasks, TaskSourceType sourceType) =>
        [.. tasks.Where(task => task.SourceType == sourceType && task.SourceId is not null).Select(task => task.SourceId!.Value).Distinct()];

    private static void AddNumbers(
        Dictionary<Guid, string> numbers,
        IReadOnlyList<WarehouseTask> tasks,
        TaskSourceType sourceType,
        IReadOnlyDictionary<Guid, string> found)
    {
        foreach (var task in tasks.Where(task => task.SourceType == sourceType && task.SourceId is not null))
        {
            if (found.GetValueOrDefault(task.SourceId!.Value) is { } number && !string.IsNullOrWhiteSpace(number))
            {
                numbers[task.Id] = number;
            }
        }
    }

    private static WarehouseTaskLine? FirstLine(WarehouseTask task) => task.Lines.MinBy(line => line.Position);

    private static IEnumerable<LocationId> LocationsOf(WarehouseTaskLine line)
    {
        yield return line.FromLocationId;
        if (line.ToLocationId is { } to)
        {
            yield return to;
        }

        foreach (var suggested in line.SuggestedLocationIds)
        {
            yield return suggested;
        }
    }

    private static IEnumerable<Guid> MembersOf(WarehouseTask task)
    {
        if (task.AssignedMemberId is { } assigned)
        {
            yield return assigned;
        }

        if (task.Status == WarehouseTaskStatus.InProgress && task.ClaimedByMemberId is { } claimer)
        {
            yield return claimer;
        }
    }

    private async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(
        Guid tenantId, IEnumerable<Guid> memberIds, CancellationToken cancellationToken)
    {
        var ids = memberIds.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(tenantId, ids, cancellationToken);
    }

    private static string? NameOf(IReadOnlyDictionary<Guid, string> names, Guid? memberId) =>
        memberId is { } id ? names.GetValueOrDefault(id) ?? UnknownName : null;

    private static string CodeOf(IReadOnlyDictionary<LocationId, string> codes, LocationId id) =>
        codes.GetValueOrDefault(id) ?? string.Empty;
}
