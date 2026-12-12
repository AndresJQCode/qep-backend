using System.Text.Json.Serialization;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Shopify.Domain;

namespace Modules.Shopify.Application;

/// <summary>
/// Spec 2026-10-15 §5.3 y §6.4: la conciliación de una tienda, la del cron (<c>ShopifyReconcileWorker</c>) y la de «Sincronizar
/// ahora» (<see cref="SyncShopifyStoreHandler"/>).
/// <list type="number">
/// <item>Toma el lease de la tienda (<see cref="IShopifyReconcileLeases"/>); si otra corrida lo tiene, 409
/// <c>shopify.store.sync_in_progress</c> sin tocar nada.</item>
/// <item>Trae, página por página, los pedidos con <c>updated_at ≥ last_reconciled_at − </c><see cref="Overlap"/> y pasa cada uno por
/// <see cref="ShopifyOrderIngestion.ApplyAsync"/>, el mismo camino del webhook: espejo, reacción de §6.3 con el estado anterior y
/// el bucle de <c>concurrency.conflict</c> contra el worker de entregas. «Sincronizar ahora» con días de historial extiende esa
/// ventana hasta antes del enlace (<see cref="ComputeSince"/>, spec 2026-10-21).</item>
/// <item>Reintenta los <c>Waiting</c> de la tienda, los más viejos primero, hasta <see cref="WaitingRetryLimit"/>, por el mismo camino
/// (con el snapshot que guardó el espejo), salvo los que la corrida acaba de traer.</item>
/// <item>Mueve <c>last_reconciled_at</c> al instante en que <b>empezó</b> la corrida; si algún pedido traído de la ventana falló
/// de forma transitoria, sólo hasta el <c>updated_at</c> más viejo de esos pedidos , y si una falla
/// no tiene <c>updated_at</c> conocido, no la mueve.</item>
/// </list>
/// <para><b>Por qué la ventana cubre lo que el webhook perdió.</b> La conciliación no depende de los webhooks: todo pedido cuyo
/// <c>updated_at</c> sea posterior al comienzo de la última corrida completa (menos el solape) entra en la siguiente. Un webhook
/// abandonado a los 8 intentos o descartado con 200 no cambia eso. Que la ventana arranque en el comienzo y no en el final de la
/// corrida anterior cubre el pedido que cambió mientras ella corría, después de traer su página; los 5 minutos de solape cubren el
/// desfase entre el reloj de QEP y el de Shopify y el retraso con que el índice de búsqueda de Shopify ve un cambio. Una corrida
/// que falla (Shopify caído, <c>THROTTLED</c> tres veces) no mueve la ventana: la siguiente vuelve a traer todo desde el mismo
/// punto, y el upsert es idempotente. Un pedido que no se pudo aplicar la mueve sólo hasta su <c>updated_at</c> (tarjeta
/// gXTzsqKn): la siguiente corrida vuelve a traerlo, pero no repite toda la ventana anterior a él.</para>
/// <para>Un pedido que falla no frena a los demás: lo que dejó pendiente en la unidad de trabajo se descarta para que el guardado
/// del siguiente no lo confirme: un snapshot no se guarda sin su reacción de §6.3.</para>
/// <para><b>Token que expira (spec 2026-11-12 §6.4).</b> Una conexión operativa sin token —venció y el worker de Integrations va
/// tarde— salta la corrida con 503 <c>sync_unavailable</c> sin llamar a Shopify ni reportar. Ante un 401 se relee el token una vez
/// por corrida: si cambió, se sigue con el nuevo; si venció, se salta sin reportar; si es el mismo, se reporta como siempre.</para>
/// </summary>
public sealed partial class ReconcileStore(
    IShopifyOrdersSource source,
    ShopifyOrderIngestion ingestion,
    IShopifyStoreRepository stores,
    IShopifyOrderMirrorRepository mirrors,
    IShopifyReconcileLeases leases,
    IShopifyReconcileFailures failures,
    ShopifyReconcileLimits limits,
    IShopifyConnectionHealth health,
    IShopifyConnectionDirectory connections,
    IShopifyUnitOfWork unitOfWork,
    IClock clock,
    TimeProvider time,
    ILogger<ReconcileStore> logger)
{
    /// <summary>D-S1: 5 minutos de solape con la corrida anterior.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    /// <summary>Lo que dura el lease si el pod muere a mitad de corrida; una corrida normal lo suelta al terminar.</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(30);

    /// <summary>§5.3: <c>THROTTLED</c> o 429 sin <c>Retry-After</c>.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(2);

    /// <summary>D-S1: tope de reintentos de <c>Waiting</c> por corrida.</summary>
    public const int WaitingRetryLimit = 200;

    /// <summary>§5.3: tras tres <c>THROTTLED</c> seguidos, la tienda se deja para la próxima corrida.</summary>
    public const int MaxConsecutiveThrottles = 3;

    private const string ConcurrencyConflict = "concurrency.conflict";

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reconcile failure counter of Shopify order {OrderId} of store {ConnectionId} (tenant {TenantId}) is unavailable; the order failure is counted in the run anyway.")]
    private static partial void LogFailureCounterUnavailable(ILogger logger, Exception exception, long orderId, Guid connectionId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Shopify order {OrderId} of store {ConnectionId} (tenant {TenantId}) skipped by the reconciliation: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string orderId, Guid connectionId, Guid tenantId, string reason);

    /// <summary>
    /// Spec 2026-10-21: desde dónde trae la corrida. La ventana normal es <c>(last_reconciled_at ?? startedAt) − </c><see cref="Overlap"/>.
    /// Sólo en <see cref="ShopifyReconcileMode.Manual"/>, con <paramref name="historyDays"/> y con la fecha del enlace, se extiende
    /// hasta <c>linkedAt − historyDays</c>; nunca se acorta (gana la más vieja). Sin <paramref name="linkedAt"/> no se inventa una
    /// fecha: se usa la normal.
    /// </summary>
    public static DateTimeOffset ComputeSince(
        DateTimeOffset? lastReconciledAt, DateTimeOffset startedAt, DateTimeOffset? linkedAt, int? historyDays, ShopifyReconcileMode mode)
    {
        var normal = (lastReconciledAt ?? startedAt) - Overlap;
        if (mode != ShopifyReconcileMode.Manual || historyDays is not { } days || linkedAt is not { } linked)
        {
            return normal;
        }

        var history = linked.AddDays(-days);
        return history < normal ? history : normal;
    }

    public async Task<ShopifySyncResult> RunAsync(ShopifyConnectionRef connection, ShopifyReconcileMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.IsOperational)
        {
            throw NotOperational();
        }

        if (string.IsNullOrWhiteSpace(connection.AccessToken))
        {
            throw TokenRefreshPending();
        }

        var started = time.GetTimestamp();
        var startedAt = clock.UtcNow;
        var store = await EnsureStoreAsync(connection, startedAt, cancellationToken);
        if (await leases.TryAcquireAsync(connection.TenantId, connection.ConnectionId, LeaseDuration, cancellationToken) is not { } lease)
        {
            throw new ResourceConflictException(
                ShopifyErrorCodes.StoreSyncInProgress, "A reconciliation of this Shopify store is already running.");
        }

        try
        {
            var run = new Run();
            foreach (var parked in await failures.ListParkedAsync(
                connection.TenantId, connection.ConnectionId, limits.MaxTransientFailuresPerOrder, cancellationToken))
            {
                run.Parked[parked.ShopifyOrderId] = parked;
            }

            var since = ComputeSince(store.LastReconciledAt, startedAt, connection.LinkedAt, store.HistoryDays, mode);
            string? cursor = null;
            var reread = false;
            do
            {
                (var page, var current) = await FetchAsync(connection, since, cursor, reread, cancellationToken);
                // El token releído ante un 401 sirve para las páginas siguientes; la red no se vuelve a usar en esta corrida.
                reread |= !ReferenceEquals(current, connection);
                connection = current;
                foreach (var snapshot in page.Orders)
                {
                    run.Fetched++;
                    await ApplyAsync(connection, snapshot, run, fromWindow: true, cancellationToken);
                }

                foreach (var unreadable in page.Skipped)
                {
                    await RecordPermanentFailureAsync(
                        connection, unreadable.OrderId, unreadable.Reason, run, blocksWindow: true, cancellationToken);
                }

                cursor = page.NextCursor;
            }
            while (cursor is not null);

            foreach (var waiting in await mirrors.ListWaitingAsync(
                connection.TenantId, connection.ConnectionId, WaitingRetryLimit, cancellationToken))
            {
                if (run.Touched.Contains(waiting.ShopifyOrderId))
                {
                    continue;
                }

                ShopifyOrderSnapshot snapshot;
                try
                {
                    snapshot = ShopifyOrderIngestion.ReadPayload(waiting.Payload);
                }
                catch (Exception exception) when (exception is System.Text.Json.JsonException or ShopifyPayloadException)
                {
                    await RecordPermanentFailureAsync(
                        connection, waiting.ShopifyOrderId, Describe(exception), run, blocksWindow: false, cancellationToken);
                    continue;
                }

                await ApplyAsync(connection, snapshot, run, fromWindow: false, cancellationToken);
            }

            if (run.WindowEnd(startedAt) is { } windowEnd)
            {
                await leases.RecordReconciledAsync(connection.TenantId, connection.ConnectionId, windowEnd, cancellationToken);
            }

            return run.Result(time.GetElapsedTime(started));
        }
        finally
        {
            // Sin el token del llamador: una corrida cancelada también suelta su lease. Sólo el suyo: si venció y otra corrida lo tomó, es de ella.
            await leases.ReleaseAsync(connection.TenantId, connection.ConnectionId, lease, CancellationToken.None);
        }
    }

    // La fila de la tienda tiene que existir para que el UPDATE del lease la encuentre. Una que la conciliación ve por primera vez
    // nace con la ventana en este instante: no se trae historial (D-S4).
    private async Task<ShopifyStore> EnsureStoreAsync(ShopifyConnectionRef connection, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (await stores.FindAsync(connection.TenantId, connection.ConnectionId, cancellationToken) is { } existing)
            {
                return existing;
            }

            // D-S4: la ventana arranca en el enlace, no en el primer contacto.
            var store = ShopifyStoreSupport.NewStore(connection, now);
            await ShopifyStoreSupport.AddNewAsync(stores, store, cancellationToken);
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return store;
            }
            catch (RequestConcurrencyException exception)
                when (string.Equals(exception.Code, ConcurrencyConflict, StringComparison.Ordinal) && attempt < 2)
            {
                // El webhook la creó a la vez: se lee la suya.
                unitOfWork.DiscardPendingChanges();
            }
        }
    }

    private async Task<(ShopifyOrdersPage Page, ShopifyConnectionRef Connection)> FetchAsync(
        ShopifyConnectionRef connection, DateTimeOffset since, string? cursor, bool reread, CancellationToken cancellationToken)
    {
        for (var throttles = 0; ;)
        {
            try
            {
                return (await source.FetchUpdatedSinceAsync(connection, since, cursor, cancellationToken), connection);
            }
            catch (ShopifyOrdersSourceException exception) when (exception.Failure == ShopifyOrdersSourceFailure.Throttled)
            {
                if (++throttles >= MaxConsecutiveThrottles)
                {
                    throw Unavailable(exception);
                }

                await Task.Delay(exception.RetryAfter ?? DefaultRetryAfter, time, cancellationToken);
            }
            catch (ShopifyOrdersSourceException exception) when (exception.Failure == ShopifyOrdersSourceFailure.Rejected)
            {
                if (!reread)
                {
                    // Spec 2026-11-12 §6.4: el worker pudo rotar el token entre la lectura y la llamada, o el token venció en medio.
                    var fresh = await connections.FindAsync(connection.TenantId, connection.ConnectionId, cancellationToken);
                    if (fresh is { IsOperational: true, AccessToken: null })
                    {
                        throw TokenRefreshPending();
                    }

                    if (fresh is { IsOperational: true, AccessToken: { Length: > 0 } token }
                        && !string.Equals(token, connection.AccessToken, StringComparison.Ordinal))
                    {
                        return await FetchAsync(fresh, since, cursor, reread: true, cancellationToken);
                    }
                }

                // §5.3: la conexión queda NeedsAttention y sale del ciclo hasta que vuelva a Active.
                await health.ReportRejectedAsync(connection.TenantId, connection.ConnectionId, cancellationToken);
                throw NotOperational(exception);
            }
            catch (ShopifyOrdersSourceException exception)
            {
                throw Unavailable(exception);
            }
        }
    }

    private async Task ApplyAsync(
        ShopifyConnectionRef connection, ShopifyOrderSnapshot snapshot, Run run, bool fromWindow, CancellationToken cancellationToken)
    {
        // Apartado: un pedido que ya falló en las últimas corridas con este mismo updated_at no se vuelve a aplicar; se trata como un fallo
        // permanente (queda con last_error, se cuenta como saltado y no frena la ventana). Si Shopify lo actualiza, se reintenta.
        if (run.Parked.TryGetValue(snapshot.OrderId, out var parked) && parked.UpdatedAt == snapshot.UpdatedAt)
        {
            await RecordPermanentFailureAsync(
                connection, snapshot.OrderId, ParkedReason(parked.ErrorType), run, blocksWindow: fromWindow, cancellationToken);
            return;
        }

        try
        {
            var row = await ingestion.ApplyAsync(connection, snapshot, cancellationToken);
            run.Touched.Add(row.ShopifyOrderId);
            run.States[row.ShopifyOrderId] = row.ImportState;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ShopifyPayloadException exception)
        {
            // La misma regla del webhook: un fallo permanente (una cabecera que el dominio no guarda) se cierra con last_error
            // y no frena la ventana. Reintentarlo da lo mismo, y congelarla clavaría la tienda en este pedido para siempre.
            unitOfWork.DiscardPendingChanges();
            run.States.Remove(snapshot.OrderId);
            await RecordPermanentFailureAsync(connection, snapshot.OrderId, Describe(exception), run, blocksWindow: fromWindow, cancellationToken);
            return;
        }
        catch (Exception exception)
        {
            // Transitorio (base, Quotations, concurrencia agotada): la ventana no pasa de su updated_at y la próxima corrida lo vuelve a
            // traer. Uno que viene del reintento de los Waiting no tiene que ver con la ventana: sólo se cuenta. Si ya van N corridas
            // seguidas con este updated_at, el fallo es determinista: se aparta.
            unitOfWork.DiscardPendingChanges();
            run.States.Remove(snapshot.OrderId);
            var errorType = exception.GetType().Name;
            if (await CountFailureAsync(connection, snapshot, errorType, cancellationToken) >= limits.MaxTransientFailuresPerOrder)
            {
                await RecordPermanentFailureAsync(
                    connection, snapshot.OrderId, ParkedReason(errorType), run, blocksWindow: fromWindow, cancellationToken);
                return;
            }

            run.Touched.Add(snapshot.OrderId);
            run.Fail(exception);
            if (fromWindow)
            {
                run.HoldWindowAt(snapshot.UpdatedAt);
            }

            return;
        }

        await ClearFailuresAsync(connection, snapshot.OrderId, cancellationToken);
    }

    /// <summary>El texto libre de <c>last_error</c> de un pedido apartado; <see cref="ShopifyLastErrorCodes"/> lo normaliza a
    /// <c>shopify.order.sync_failed</c>.</summary>
    private static string ParkedReason(string errorType) => $"reconcile_parked: {errorType}";

    // Las fallas seguidas con este updated_at, contando la de ahora. Que el contador no responda no esconde la falla del pedido (ya se
    // cuenta en la corrida): se anota y el pedido sigue como transitorio.
    private async Task<int> CountFailureAsync(
        ShopifyConnectionRef connection, ShopifyOrderSnapshot snapshot, string errorType, CancellationToken cancellationToken)
    {
        try
        {
            return await failures.RecordAsync(
                connection.TenantId, connection.ConnectionId, snapshot.OrderId, snapshot.UpdatedAt, errorType, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFailureCounterUnavailable(logger, exception, snapshot.OrderId, connection.ConnectionId, connection.TenantId);
            return 0;
        }
    }

    // El pedido se aplicó bien: su cuenta se reinicia. Una cuenta que no se pudo borrar sólo adelantaría el apartado de un pedido que
    // vuelva a fallar, así que no tumba la corrida.
    private async Task ClearFailuresAsync(ShopifyConnectionRef connection, long orderId, CancellationToken cancellationToken)
    {
        try
        {
            await failures.ClearAsync(connection.TenantId, connection.ConnectionId, orderId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFailureCounterUnavailable(logger, exception, orderId, connection.ConnectionId, connection.TenantId);
        }
    }

    /// <summary>
    /// Un pedido que no se puede aplicar ni se podrá: se cuenta (<see cref="ShopifySyncResult.Skipped"/>) y, si su fila del espejo
    /// existe, queda con <paramref name="reason"/> en <c>last_error</c> para que la bandeja lo muestre. Un pedido nuevo con la
    /// cabecera rota no tiene fila (el dominio no la guarda): queda contado y en el log del worker. Perder la carrera al anotar no
    /// importa (otro escritor tocó la fila); cualquier otra falla al guardar sí es transitoria y frena la ventana, salvo la de un
    /// <c>Waiting</c> reintentado (<paramref name="blocksWindow"/> en <c>false</c>), que no tiene que ver con ella.
    /// </summary>
    private async Task RecordPermanentFailureAsync(
        ShopifyConnectionRef connection, long? orderId, string reason, Run run, bool blocksWindow, CancellationToken cancellationToken)
    {
        run.Skipped++;
        // Sin fila del espejo (pedido nuevo con la cabecera rota, o un GID no numérico) éste es el único rastro, porque la
        // ventana avanza. Sólo tenant, conexión, id y motivo: el motivo es el texto fijo de la excepción del parser o del dominio,
        // que nombra el campo y nunca su valor; nada del comprador ni del cuerpo.
        LogSkipped(logger, orderId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown", connection.ConnectionId, connection.TenantId, reason);
        if (orderId is not { } id)
        {
            return;
        }

        run.Touched.Add(id);
        try
        {
            if (await mirrors.FindAsync(connection.TenantId, connection.ConnectionId, id, cancellationToken) is { } row)
            {
                row.RecordLastError(reason);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }
        catch (RequestConcurrencyException exception)
            when (string.Equals(exception.Code, ConcurrencyConflict, StringComparison.Ordinal))
        {
            unitOfWork.DiscardPendingChanges();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            unitOfWork.DiscardPendingChanges();
            run.Fail(exception);
            if (blocksWindow)
            {
                // Sin updated_at conocido (el pedido era ilegible): no hay hasta dónde avanzar.
                run.BlockWindow();
            }
        }
    }

    /// <summary>El <c>last_error</c> con el formato del webhook (<c>invalid_payload: campo: mensaje</c>).</summary>
    private static string Describe(Exception exception) => exception switch
    {
        ShopifyPayloadException { Field.Length: > 0 } payload =>
            $"{ShopifyDeliveryResult.InvalidPayloadPrefix}: {payload.Field}: {payload.Message}",
        ShopifyPayloadException payload => $"{ShopifyDeliveryResult.InvalidPayloadPrefix}: {payload.Message}",
        _ => $"{ShopifyDeliveryResult.InvalidPayloadPrefix}: payload: The mirror payload is not a readable snapshot.",
    };

    private static ShopifyDomainException NotOperational(Exception? inner = null) => inner is null
        ? new(ShopifyErrorCodes.StoreNotOperational, "The Shopify connection is not operational.")
        : new(ShopifyErrorCodes.StoreNotOperational, "Shopify rejected the store credentials; the connection was reported.", inner);

    private static ServiceUnavailableException TokenRefreshPending() =>
        new(ShopifyErrorCodes.StoreSyncUnavailable, "The Shopify access token is waiting for its refresh; the next run retries.");

    private static ServiceUnavailableException Unavailable(ShopifyOrdersSourceException exception) =>
        new(ShopifyErrorCodes.StoreSyncUnavailable, $"Shopify could not be reconciled now ({exception.Failure}); the next run retries.");

    private sealed class Run
    {
        public int Fetched { get; set; }

        public int Failed { get; private set; }

        public int Skipped { get; set; }

        /// <summary>Los pedidos que la corrida ya intentó: el reintento de los <c>Waiting</c> no los repite.</summary>
        public HashSet<long> Touched { get; } = [];

        /// <summary>Los pedidos apartados al empezar la corrida (tarjeta gXTzsqKn), por id de Shopify.</summary>
        public Dictionary<long, ShopifyParkedOrder> Parked { get; } = [];

        public string? FirstError { get; private set; }

        /// <summary>El <c>updated_at</c> más viejo de los pedidos traídos de la ventana que fallaron: la ventana no pasa de ahí.</summary>
        public DateTimeOffset? LowWaterMark { get; private set; }

        /// <summary>Una falla sin <c>updated_at</c> conocido: la ventana no se mueve.</summary>
        public bool BlocksWindow { get; private set; }

        public void HoldWindowAt(DateTimeOffset updatedAt) =>
            LowWaterMark = LowWaterMark is { } current && current <= updatedAt ? current : updatedAt;

        public void BlockWindow() => BlocksWindow = true;

        /// <summary>Hasta dónde mueve la corrida <c>last_reconciled_at</c>; <c>null</c> si no lo mueve. Nunca más allá del comienzo.</summary>
        public DateTimeOffset? WindowEnd(DateTimeOffset startedAt) => BlocksWindow ? null
            : LowWaterMark is { } low && low < startedAt ? low
            : startedAt;

        /// <summary>El estado final de cada pedido que la corrida tocó, por id de Shopify.</summary>
        public Dictionary<long, ShopifyImportState> States { get; } = [];

        public void Fail(Exception exception)
        {
            Failed++;
            FirstError ??= exception.GetType().Name;
        }

        public ShopifySyncResult Result(TimeSpan elapsed) => new(
            Fetched,
            Count(ShopifyImportState.Imported),
            Count(ShopifyImportState.Waiting),
            Count(ShopifyImportState.Cancelled),
            Count(ShopifyImportState.Ignored),
            (long)elapsed.TotalMilliseconds)
        {
            Failed = Failed,
            FirstError = FirstError,
            Skipped = Skipped,
            WaitingOrderIds = [.. States.Where(pair => pair.Value == ShopifyImportState.Waiting).Select(pair => pair.Key).Order()],
        };

        private int Count(ShopifyImportState state) => States.Values.Count(value => value == state);
    }
}

/// <summary>Spec 2026-10-21: quién pide la conciliación. Sólo <see cref="Manual"/> («Sincronizar ahora») usa los días de historial
/// de la tienda; <see cref="Scheduled"/> (el cron) sigue con la ventana normal para no releer 30 días en cada ciclo.</summary>
public enum ShopifyReconcileMode
{
    Scheduled,
    Manual,
}

/// <summary>
/// §5.3 y §7: lo que responde «Sincronizar ahora» y lo que el cron deja en su log. <see cref="Fetched"/> son los pedidos que
/// Shopify devolvió en la ventana; <see cref="Imported"/>, <see cref="Waiting"/>, <see cref="Cancelled"/> e <see cref="Ignored"/>
/// cuentan cómo <b>quedaron</b> todos los pedidos que la corrida tocó (los traídos y los <c>Waiting</c> reintentados), no sólo los
/// que cambiaron: es lo que el aviso de la pantalla dice («3 importados, 2 en espera») sin que el cliente tenga que pedir la
/// bandeja para entenderlo. Los cuatro viajan siempre, también en cero (BFF). <see cref="Failed"/> (transitorios: frenan la
/// ventana), <see cref="FirstError"/> (sólo el tipo de la excepción, nunca su mensaje) y <see cref="Skipped"/> (permanentes: quedan
/// con <c>last_error</c> en el espejo y no frenan la ventana) son para el log del worker y no viajan: §7 fija la forma de la respuesta.
/// </summary>
public sealed record ShopifySyncResult(int Fetched, int Imported, int Waiting, int Cancelled, int Ignored, long DurationMs)
{
    [JsonIgnore]
    public int Failed { get; init; }

    [JsonIgnore]
    public string? FirstError { get; init; }

    [JsonIgnore]
    public int Skipped { get; init; }

    /// <summary>Spec 2026-11-17 (onboarding) §4.2: los ids de Shopify de los pedidos que la corrida dejó en espera, en orden. Son para
    /// el resumen del asistente (<c>source=setup</c>), que agrupa sólo los de esta corrida; no viajan.</summary>
    [JsonIgnore]
    public IReadOnlyList<long> WaitingOrderIds { get; init; } = [];
}
