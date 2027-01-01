using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma la novedad que nace de una línea de tarea (spec 2026-11-26 §8.4). No guarda: comparte la transacción del handler que
/// la llama, con la misma <c>Idempotency-Key</c>. La numeración toma un lock de transacción, así que va antes de cualquier llamada
/// al ledger (orden de bloqueos: números antes que saldos).</summary>
public sealed class TaskIncidentRecorder(
    IIncidentRepository incidents,
    IWmsEvidenceLookup evidenceLookup,
    IVariantProfileRepository profiles,
    IWarehouseTaskRepository tasks,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay,
    IWarehouseRepository warehouses)
{
    /// <summary>La clave de stock que un <c>Count</c> de verificación cuenta y, si ya hay uno abierto sobre ella, ese <c>Count</c>
    /// ya bloqueado (con su número, para la historia de la novedad).</summary>
    public sealed record VerificationTarget(
        Guid WarehouseId,
        Guid OwnerId,
        Guid LocationId,
        Guid VariantId,
        Guid? LotId,
        StockStatus Status,
        Guid? OpenCountId,
        string? OpenCountNumber);

    /// <summary>El <c>Count</c> de un destino, el que ya estaba abierto o el recién creado, con su número.</summary>
    public sealed record OpenedCount(VerificationTarget Target, Guid TaskId, string Number);

    /// <summary>Primera mitad de la verificación (DA-44), que va <b>antes de numerar la novedad</b>: si la novedad pide un conteo
    /// ciego de su ubicación y la variante no es de series (a una de series no se le genera <c>Count</c>: el supervisor acepta),
    /// toma el <c>count-key</c> de la clave, busca el <c>Count</c> abierto sobre ella y, si hay uno, lo bloquea y confirma que sigue
    /// abierto. Devuelve <c>null</c> si no hay nada que verificar. El orden de bloqueos es operario → su tarea → <c>count-key</c> →
    /// el <c>Count</c> abierto → numeraciones → saldos: la acción <c>count</c> ya tiene la fila del <c>Count</c> y luego numera
    /// (ajuste y novedad), así que quien enlaza tiene que pedir esa fila <b>antes</b> de tomar <c>incident-seq</c>.</summary>
    public async Task<VerificationTarget?> LockVerificationAsync(
        IncidentType type,
        IncidentSubject subject,
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!IncidentCatalog.RequestsVerification(type) || subject.Location is not { } location || subject.VariantId is not { } variant)
        {
            return null;
        }

        // Una novedad suelta no trae estado: lo que se verifica es lo disponible.
        return await LockCountTargetAsync(
            tenantId, warehouseId, ownerId, location.Value, variant, subject.LotId?.Value, subject.StockStatus ?? StockStatus.Available,
            cancellationToken);
    }

    /// <summary>La mitad de <see cref="LockVerificationAsync"/> que no mira el tipo de la novedad: toma el <c>count-key</c> de la clave y
    /// bloquea el <c>Count</c> abierto sobre ella, si lo hay. <c>null</c> si la variante es de series (no se genera <c>Count</c>). Lo
    /// llama también el conteo nuevo que se pide cuando el saldo cambió desde un conteo (ver <see cref="CountVarianceFreshness"/>).</summary>
    public async Task<VerificationTarget?> LockCountTargetAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid location,
        Guid variant,
        Guid? lot,
        StockStatus status,
        CancellationToken cancellationToken)
    {
        var profile = await profiles.FindAsync(tenantId, variant, cancellationToken);
        if (profile?.Tracking == TrackingPolicy.Serial)
        {
            return null;
        }

        // La bodega se lee sin bloquear, antes del count-key.
        var atDock = await BlindCountOnHand.AtReceivingDockAsync(warehouses, tenantId, warehouseId, location, cancellationToken);
        var targets = await LockPickedAsync(
            tenantId, warehouseId, [new CountCandidate(new StockKey(ownerId, location, variant, lot, status), atDock)], cancellationToken);
        return targets[0];
    }

    /// <summary>Como <see cref="LockCountTargetAsync"/> para varias claves de una bodega ya cargada, sin mirar si la variante es de
    /// series (eso lo decide quien llama), con tope: un destino por cada clave que ya tiene <c>Count</c> abierto (las primeras
    /// <paramref name="maxCounts"/>) y por cada una de las que se eligen entre las demás para pedirles uno (a lo sumo
    /// <paramref name="maxNew"/>, y sin pasar entre todas de <paramref name="maxCounts"/>; ver <c>RfidCountRules.NextToCount</c>), en
    /// el orden recibido. Las demás no vienen, y tampoco una abierta que se cerró mientras se esperaba su fila: su <c>count-key</c> no
    /// se tomó y pedirlo después de la fila invertiría el orden, así que entra en la siguiente llamada.
    /// <para>Toma el <c>count-key</c> sólo de las elegidas, en una sentencia, y después las filas de todos los <c>Count</c> que
    /// devuelve, en otra. Sin claves no toma nada.</para></summary>
    public async Task<IReadOnlyList<VerificationTarget>> LockCountTargetsAsync(
        Guid tenantId, Warehouse warehouse, IReadOnlyList<StockKey> keys, int maxCounts, int maxNew, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return [];
        }

        var warehouseId = warehouse.Id.Value;
        CountCandidate[] candidates = [.. keys.Select(key => new CountCandidate(key, warehouse.IsReceiving(new LocationId(key.LocationId))))];
        var open = await FindOpenAsync(tenantId, warehouseId, candidates, cancellationToken);
        candidates = [.. candidates.Select(candidate => candidate with { OpenTaskId = OldestOf(open, candidate)?.TaskId })];

        var reused = candidates.Where(candidate => candidate.OpenTaskId is not null).Take(maxCounts).ToList();
        var chosen = await ChooseAsync(
            tenantId,
            warehouse,
            [.. candidates.Where(candidate => candidate.OpenTaskId is null)],
            Math.Min(maxNew, maxCounts - reused.Count),
            cancellationToken);
        var picked = reused.Concat(chosen).ToHashSet();
        return await LockPickedAsync(tenantId, warehouseId, [.. candidates.Where(picked.Contains)], cancellationToken);
    }

    /// <summary>Una clave de la que se pide conteo. <see cref="OpenTaskId"/> es el <c>Count</c> abierto que se vio antes de tomar
    /// candados y se va a reutilizar: de esa clave no se toma el <c>count-key</c>.</summary>
    private sealed record CountCandidate(StockKey Key, bool AtDock, Guid? OpenTaskId = null);

    private async Task<IReadOnlyList<CountCandidate>> ChooseAsync(
        Guid tenantId, Warehouse warehouse, IReadOnlyList<CountCandidate> candidates, int max, CancellationToken cancellationToken)
    {
        if (candidates.Count <= max)
        {
            return candidates;
        }

        if (max <= 0)
        {
            return [];
        }

        // La historia sólo decide quién entra: se consulta cuando no caben todas.
        StockKey[] keys = [.. candidates.Select(candidate => candidate.Key)];
        var history = await tasks.FindLastCountsAsync(tenantId, warehouse.Id.Value, keys, cancellationToken);
        var next = RfidCountRules.NextToCount(keys, history, location => warehouse.IsReceiving(new LocationId(location)), max);
        return [.. candidates.Where(candidate => next.Contains(candidate.Key))];
    }

    private Task<IReadOnlyList<OpenCountRef>> FindOpenAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<CountCandidate> candidates, CancellationToken cancellationToken) =>
        tasks.FindOpenCountsAsync(
            tenantId,
            warehouseId,
            [.. candidates.SelectMany(candidate => BlindCountOnHand.KeysOf(candidate.Key, candidate.AtDock)).Distinct()],
            cancellationToken);

    // El más antiguo de los que ven la clave.
    private static OpenCountRef? OldestOf(IEnumerable<OpenCountRef> open, CountCandidate candidate)
    {
        var seen = BlindCountOnHand.KeysOf(candidate.Key, candidate.AtDock);
        return open.FirstOrDefault(found => seen.Contains(found.Key));
    }

    // Los count-key de las que no traen Count (en orden de StockKeyComparer), después las filas de los Count abiertos (en orden de id) y
    // después se vuelven a mirar: si un conteo se cerró entre la búsqueda y el bloqueo, cuenta como que no hay. Riesgo T8 #3, revisión M2:
    // en el muelle de recepción un conteo cuenta el bin entero (Available y Received juntos, BlindCount), así que los dos estados comparten
    // count-key y un solo Count abierto: si no, habría dos conteos del mismo bin y cada uno vería la diferencia del otro. Fuera del muelle
    // cada estado sigue con su clave.
    private async Task<IReadOnlyList<VerificationTarget>> LockPickedAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyList<CountCandidate> picked, CancellationToken cancellationToken)
    {
        CountCandidate[] missing = [.. picked.Where(candidate => candidate.OpenTaskId is null)];
        await unitOfWork.LockAllAsync(
            [
                .. missing
                    .Select(candidate => candidate.Key with { Status = BlindCount.CountKeyStatus(candidate.Key.Status, candidate.AtDock) })
                    .Distinct()
                    .Order(StockKeyComparer.Instance)
                    .Select(key => CountKey(tenantId, key)),
            ],
            cancellationToken);

        // Otro pudo abrir uno mientras se esperaba el count-key.
        var open = await FindOpenAsync(tenantId, warehouseId, missing, cancellationToken);
        Guid[] rows =
        [
            .. picked.Select(candidate => candidate.OpenTaskId).OfType<Guid>().Concat(open.Select(found => found.TaskId)).Distinct(),
        ];
        var locked = rows.Length == 0 ? [] : await tasks.LockManyAsync(tenantId, rows, cancellationToken);

        // Con las filas bloqueadas se vuelve a mirar el estado.
        var refs = locked.Count == 0
            ? new Dictionary<Guid, TaskRef>()
            : await tasks.FindRefsAsync(tenantId, locked, cancellationToken);
        bool StillOpen(Guid taskId) =>
            refs.TryGetValue(taskId, out var task) && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled);
        var stillOpen = open.Where(found => StillOpen(found.TaskId)).ToList();

        var targets = new List<VerificationTarget>();
        foreach (var candidate in picked)
        {
            var openId = candidate.OpenTaskId;
            if (openId is { } reused && !StillOpen(reused))
            {
                continue;
            }

            openId ??= OldestOf(stillOpen, candidate)?.TaskId;
            var key = candidate.Key;
            targets.Add(new VerificationTarget(
                warehouseId, key.OwnerId, key.LocationId, key.VariantId, key.LotId, key.Status, openId,
                openId is { } id ? refs[id].Number : null));
        }

        return targets;
    }

    private static string CountKey(Guid tenantId, StockKey key) =>
        $"count-key:{tenantId:D}:{key.OwnerId:D}:{key.LocationId:D}:{key.VariantId:D}:{key.LotId?.ToString("D") ?? "none"}:{key.Status}";

    /// <summary>El <c>Count</c> que sustituye a uno cuyo ajuste quedó viejo: el que ya estaba abierto sobre la clave, o uno nuevo de una
    /// línea, publicado, del sistema y con <paramref name="source"/> (la <c>CountVariance</c> rechazada) como origen. Devuelve su id y
    /// su número. El número de la tarea toma <c>task-seq</c>.</summary>
    public async Task<(Guid TaskId, string Number)> OpenRecountAsync(
        Incident source, VerificationTarget target, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (target.OpenCountId is { } openId)
        {
            return (openId, target.OpenCountNumber ?? string.Empty);
        }

        var number = await tasks.NextNumberAsync(source.TenantId, await numberingDay.OfAsync(source.TenantId, now, cancellationToken), cancellationToken);
        var count = AddCount(source.TenantId, number, target, TaskSourceType.Incident, source.Id, now);
        return (count.Id, count.Number);
    }

    /// <summary>Los <c>Count</c> de varios destinos ya bloqueados (<see cref="LockCountTargetsAsync"/>): reutiliza el abierto y crea los
    /// que faltan, en el orden recibido. Numera con una sola llamada, y sólo si falta alguno, así que <c>task-seq</c> va después de todos
    /// los candados de conteo.</summary>
    public async Task<IReadOnlyList<OpenedCount>> OpenCountsAsync(
        Guid tenantId,
        IReadOnlyList<VerificationTarget> targets,
        TaskSourceType sourceType,
        Guid sourceId,
        DateOnly numberingDay,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var missing = targets.Count(target => target.OpenCountId is null);
        var numbers = missing > 0
            ? await tasks.NextNumbersAsync(tenantId, numberingDay, missing, cancellationToken)
            : [];

        var opened = new List<OpenedCount>();
        var created = 0;
        foreach (var target in targets)
        {
            if (target.OpenCountId is { } openId)
            {
                opened.Add(new OpenedCount(target, openId, target.OpenCountNumber ?? string.Empty));
            }
            else
            {
                var count = AddCount(tenantId, numbers[created++], target, sourceType, sourceId, now);
                opened.Add(new OpenedCount(target, count.Id, count.Number));
            }
        }

        return opened;
    }

    private WarehouseTask AddCount(
        Guid tenantId, string number, VerificationTarget target, TaskSourceType sourceType, Guid sourceId, DateTimeOffset now)
    {
        var count = WarehouseTask.CreateCount(
            tenantId,
            number,
            new WarehouseId(target.WarehouseId),
            new OwnerId(target.OwnerId),
            [WarehouseTaskLine.CreateCount(
                target.VariantId,
                target.LotId is { } lot ? new LotId(lot) : null,
                target.Status,
                new LocationId(target.LocationId))],
            sourceType,
            sourceId,
            now);
        tasks.Add(count);
        return count;
    }

    /// <summary>Segunda mitad: con la novedad ya armada, la enlaza al <c>Count</c> abierto o genera uno nuevo, de una línea, publicado,
    /// del sistema y con la novedad como origen. El número de la tarea toma <c>task-seq</c>, después de <c>incident-seq</c>.</summary>
    public async Task LinkVerificationAsync(
        Incident incident, VerificationTarget? target, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);
        if (target is null)
        {
            return;
        }

        if (target.OpenCountId is { } openId)
        {
            incident.LinkVerification(openId, now, target.OpenCountNumber);
            return;
        }

        var number = await tasks.NextNumberAsync(incident.TenantId, await numberingDay.OfAsync(incident.TenantId, now, cancellationToken), cancellationToken);
        var count = AddCount(incident.TenantId, number, target, TaskSourceType.Incident, incident.Id, now);
        incident.LinkVerification(count.Id, now, count.Number);
    }

    /// <summary>Las fotos que el operario adjuntó, como evidencia (DA-49). Se de-duplican primero; más de
    /// <see cref="Incident.MaxEvidence"/> distintas, una de otro tenant, de otro tipo de dueño o que no existe es 422
    /// <c>wms.incident.evidence_invalid</c>. Cuentan en cualquier estado: pueden estar subiendo todavía.</summary>
    public async Task<IReadOnlyList<IncidentEvidence>> ResolveEvidenceAsync(
        Guid tenantId, IReadOnlyList<Guid>? photoFileIds, CancellationToken cancellationToken)
    {
        var distinct = (photoFileIds ?? []).Distinct().ToArray();
        if (distinct.Length == 0)
        {
            return [];
        }

        if (distinct.Length > Incident.MaxEvidence)
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentEvidenceInvalid, $"Una novedad lleva a lo sumo {Incident.MaxEvidence} evidencias.");
        }

        var found = await evidenceLookup.FindEvidenceAsync(tenantId, distinct, cancellationToken);
        return distinct.All(found.Contains)
            ? [.. distinct.Select(fileId => IncidentEvidence.Create(fileId, IncidentEvidenceKind.Photo, null))]
            : throw new WmsDomainException(
                WmsErrorCodes.IncidentEvidenceInvalid, "Una de las fotos no es evidencia de bodega de este tenant.");
    }

    /// <param name="expected">Lo que faltaba de la línea.</param>
    /// <param name="actual">Lo que el operario encontró.</param>
    /// <param name="reportedAt">La hora del escaneo.</param>
    /// <param name="now">La hora del servidor.</param>
    public async Task<Incident> ReportFromLineAsync(
        WarehouseTask task,
        WarehouseTaskLine line,
        IncidentType type,
        decimal expected,
        decimal actual,
        LotId? lot,
        string? note,
        IReadOnlyList<Guid>? photoFileIds,
        Guid member,
        string deviceId,
        string operationKey,
        DateTimeOffset reportedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(line);

        var subject = new IncidentSubject(
            task.Id, line.Id, line.FromLocationId, line.VariantId, lot, line.StockStatus, expected, actual);
        return await ReportAsync(task, subject, type, note, photoFileIds, member, deviceId, operationKey, reportedAt, now, cancellationToken);
    }

    /// <summary>Como <see cref="ReportFromLineAsync"/> pero con el sujeto armado por quien llama: el bin lleno de un almacenamiento
    /// dirigido no es el origen de la línea (spec T4 §5.5). Mismo orden de bloqueos: evidencia → <c>count-key</c> y el <c>Count</c>
    /// abierto → <c>incident-seq</c> → <c>task-seq</c>.</summary>
    public async Task<Incident> ReportAsync(
        WarehouseTask task,
        IncidentSubject subject,
        IncidentType type,
        string? note,
        IReadOnlyList<Guid>? photoFileIds,
        Guid member,
        string deviceId,
        string operationKey,
        DateTimeOffset reportedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(subject);

        // La evidencia se valida antes de numerar: una foto ajena no toma el lock de numeración.
        var evidence = await ResolveEvidenceAsync(task.TenantId, photoFileIds, cancellationToken);
        // Antes de numerar: el count-key y el Count abierto van antes que incident-seq (ver LockVerificationAsync).
        var verification = await LockVerificationAsync(
            type, subject, task.TenantId, task.WarehouseId.Value, task.OwnerId.Value, cancellationToken);
        var number = await incidents.NextNumberAsync(task.TenantId, await numberingDay.OfAsync(task.TenantId, now, cancellationToken), cancellationToken);
        var incident = Incident.Report(
            task.TenantId,
            number,
            task.WarehouseId,
            task.OwnerId,
            type,
            subject,
            note,
            null,
            null,
            evidence,
            member,
            deviceId,
            operationKey,
            reportedAt,
            now);
        await LinkVerificationAsync(incident, verification, now, cancellationToken);
        incidents.Add(incident);
        return incident;
    }

    /// <summary>La acción que llegó con un lease perdido (DA-48): el comando, con los textos que su <c>From</c> recorta ya sin los espacios
    /// de los extremos, y sin el <c>leaseToken</c>. Si esa
    /// <c>Idempotency-Key</c> ya dejó su novedad no agrega otra. No guarda: el runner confirma la transacción con sólo esto y después
    /// responde 409. Una línea que no es de la tarea no pone sujeto de línea: la tarea existe y lo que importa es el hecho físico.
    /// El lote que viaja en la acción queda sólo en el JSON: la FK de la novedad al lote no mira el tenant y un id cualquiera
    /// rompería el guardado.</summary>
    public async Task RecordSyncConflictAsync(
        WarehouseTask task,
        WarehouseTaskLine? line,
        Guid member,
        string deviceId,
        string operationKey,
        string action,
        object rawCommand,
        decimal? quantity,
        DateTimeOffset occurredAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(rawCommand);

        if (await incidents.ExistsWithOperationKeyAsync(task.TenantId, operationKey, cancellationToken))
        {
            return;
        }

        var payload = JsonSerializer.SerializeToNode(rawCommand, rawCommand.GetType(), JsonSerializerOptions.Web) as JsonObject
            ?? new JsonObject();
        payload["action"] = action;
        payload.Remove("leaseToken");

        var subject = line is null
            ? new IncidentSubject(task.Id, null, null, null, null, null, null, quantity)
            : new IncidentSubject(
                task.Id,
                line.Id,
                line.FromLocationId,
                line.VariantId,
                line.LotId,
                line.StockStatus,
                null,
                quantity,
                // T4b §5.6: la línea de placa no tiene variante; la placa es lo que aceptar el conflicto vuelve a mover.
                HandlingUnitId: line.IsHandlingUnitLine ? line.HandlingUnitId : null);
        var inWindow = occurredAt >= now.AddDays(-LedgerEntryRules.MaxPastDays)
            && occurredAt <= now.AddMinutes(LedgerEntryRules.MaxFutureMinutes);
        var number = await incidents.NextNumberAsync(task.TenantId, await numberingDay.OfAsync(task.TenantId, now, cancellationToken), cancellationToken);
        incidents.Add(Incident.Report(
            task.TenantId,
            number,
            task.WarehouseId,
            task.OwnerId,
            IncidentType.SyncConflict,
            subject,
            $"La acción '{action}' llegó con el reclamo de la tarea perdido y no se aplicó.",
            null,
            payload.ToJsonString(),
            [],
            member,
            deviceId,
            operationKey,
            inWindow ? occurredAt : now,
            now));
    }
}
