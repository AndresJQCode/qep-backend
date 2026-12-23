namespace Modules.Invoicing.Domain;

/// <summary>
/// Spec 2026-11-18 §5.6: una factura que QEP le pidió al proveedor de facturación, una fila por factura (<see cref="Kind"/>: la del pedido o, con
/// <c>freight_separate_invoice</c>, también la del flete). Guarda la petición entera (<see cref="RequestJson"/>) y su
/// <see cref="IdempotencyKey"/>: un reintento reenvía <b>los mismos bytes</b> con la misma clave, sin rearmar ni validar de nuevo, así
/// el proveedor devuelve la que ya creó (la única excepción es <see cref="ResendAdjusted"/>, cuando el proveedor la rechazó por el redondeo de los
/// pagos). <see cref="RequestJson"/> lleva datos del cliente: sólo lo leen los handlers del módulo, nunca sale en
/// un <c>GET</c> ni en un log, y el <c>ToString</c> no lo escribe. Una fila por pedido y tipo está «vigente» salvo que esté
/// <c>Rejected</c>, <c>Failed</c> o <c>Annulled</c> (índice único parcial <c>IX_invoices_tenant_order_kind</c>).
/// <para>Una factura nace de un solo origen: un pedido (<see cref="OrderId"/>) o un Cobro de proyecto (<see cref="ProjectChargeId"/>),
/// nunca de los dos ni de ninguno (<c>CK_invoices_source</c>). La de un cobro es <see cref="InvoiceKind.ProjectCharge"/> y su
/// vigente es una por cobro (<c>IX_invoices_tenant_project_charge</c>).</para>
/// <para>«Por confirmar» (spec 2026-11-24 §3) no es un estado aparte: es una <c>Pending</c> con <see cref="UnansweredAt"/>, es decir,
/// con un envío del que no se sabe si el proveedor creó la factura. Una así nunca pasa a <c>Rejected</c>: la reenvía una persona con la misma
/// clave o declara si existe en el proveedor.</para>
/// <para>Cada fila guarda el proveedor con que nació (<see cref="ProviderKey"/>), su conexión y los tres plazos que ese proveedor
/// declaró (<see cref="InvoiceTimings"/>): la regla «vencido el plazo seguro no se reenvía y resuelve una persona» vale para la clave
/// que se mandó con los plazos de ese momento, y la factura se sigue leyendo aunque la empresa cambie de proveedor.</para>
/// </summary>
public sealed class Invoice
{
    public const int KeyMaxLength = 30;
    public const int ProviderKeyMaxLength = 40;
    public const int ProviderIdMaxLength = 100;
    public const int NumberMaxLength = 50;
    public const int CufeMaxLength = 200;
    public const int ErrorCodeMaxLength = 100;
    public const int ErrorDetailMaxLength = 1000;

    private Invoice()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>La clave del proveedor con que se pidió (<c>IInvoicingProvider.Key</c>). Se fija al crear la fila y no cambia: todo lo
    /// que vuelve a hablar con el proveedor sobre esta fila lo resuelve por ella, nunca por la asignación vigente de la empresa.</summary>
    public string ProviderKey { get; private set; } = string.Empty;

    /// <summary>La conexión (la cuenta del proveedor en Integraciones) con que se pidió. Se fija al crear la fila y no cambia.</summary>
    public Guid ConnectionId { get; private set; }

    /// <summary>Una <c>Pending</c> de más de esto no se reenvía sola: no se sabe cuánto recuerda el proveedor la clave y pasado ese
    /// tiempo reenviar puede duplicar. Pasa a <see cref="InvoiceStatus.Unknown"/> y la resuelve una persona. Es el
    /// <see cref="InvoiceTimings.SafeResendWindow"/> del proveedor al crearla.</summary>
    public TimeSpan StaleAfter { get; private set; }

    /// <summary>Cuánto dura el reclamo de un envío en curso. Cubre el peor caso de un pedido, con cada llamada hasta su plazo, porque
    /// nace antes de preparar la factura y también protege a la de flete, que sale después. Dentro de la ventana, otro «Generar
    /// factura» del mismo pedido no vuelve a mandar la petición que ya va en camino; si el proceso murió, pasada la ventana se retoma.</summary>
    public TimeSpan SendLease { get; private set; }

    /// <summary>Cuánto hay que esperar desde el último envío sin respuesta para declarar que la factura no existe: el proveedor puede
    /// seguir procesándola después de que QEP deja de esperar, y «No existe» es la única acción que libera el pedido para facturar con
    /// otra clave.</summary>
    public TimeSpan MissingResolutionDelay { get; private set; }

    /// <summary>El pedido que factura, o <c>null</c> en la factura de un Cobro de proyecto. Referencia blanda.</summary>
    public Guid? OrderId { get; private set; }

    /// <summary>El Cobro de proyecto que factura, o <c>null</c> en la de un pedido. Referencia blanda a Projects.</summary>
    public Guid? ProjectChargeId { get; private set; }

    public InvoiceKind Kind { get; private set; }

    public InvoiceStatus Status { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>El cuerpo que se le manda al proveedor para crearla (opaco para este módulo), tal como se mandó la primera vez. Nunca sale
    /// de la capa de aplicación.</summary>
    public string RequestJson { get; private set; } = string.Empty;

    public string? ProviderInvoiceId { get; private set; }

    /// <summary>El número que el proveedor le dio (<c>FV-1-123</c>).</summary>
    public string? Number { get; private set; }

    public string? Cufe { get; private set; }

    /// <summary>El total que devolvió el proveedor al crearla.</summary>
    public decimal? ProviderTotal { get; private set; }

    /// <summary>En un rechazo por pagos que no suman, el total que el proveedor esperaba (se muestra junto al de QEP). Sólo ajusta los pagos si la
    /// diferencia es de redondeo (<see cref="ResendAdjusted"/>).</summary>
    public decimal? ExpectedPaymentsTotal { get; private set; }

    public string? ErrorCode { get; private set; }

    public string? ErrorDetail { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>La versión del pedido al armar la petición; en la factura de un Cobro de proyecto, la versión del cobro.</summary>
    public long OrderVersion { get; private set; }

    /// <summary>El pedido ya no estaba en <see cref="OrderVersion"/> cuando el proveedor la creó: la pantalla lo avisa.</summary>
    public bool OrderChanged { get; private set; }

    /// <summary>Desde cuándo un «Generar factura» la está mandando. <c>null</c> si nadie la está mandando.</summary>
    public DateTimeOffset? SendingSince { get; private set; }

    /// <summary>Desde cuándo hay un envío del que no se sabe si el proveedor creó la factura (el primero). Con valor, la fila ya no se puede
    /// rechazar.</summary>
    public DateTimeOffset? UnansweredAt { get; private set; }

    /// <summary>El último envío sin respuesta: desde ahí se cuenta <see cref="MissingResolutionDelay"/>.</summary>
    public DateTimeOffset? LastUnansweredAt { get; private set; }

    /// <summary>Id de membresía de quien la pidió, como <c>InvoicedBy</c> del pedido.</summary>
    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Vigente: cuenta para el pedido (todo menos <c>Rejected</c>, <c>Failed</c> y <c>Annulled</c>).</summary>
    public bool IsLive => Status is not (InvoiceStatus.Rejected or InvoiceStatus.Failed or InvoiceStatus.Annulled);

    /// <summary>Saliendo o sin resolver (<c>Pending</c> o <c>Unknown</c>): la marca manual del pedido espera.</summary>
    public bool IsOpen => Status is InvoiceStatus.Pending or InvoiceStatus.Unknown;

    /// <summary>Se puede mandar a la DIAN: existe en el proveedor (con su id) y no está ya estampada.</summary>
    public bool CanStamp => Status is InvoiceStatus.Created or InvoiceStatus.StampRejected && ProviderInvoiceId is not null;

    /// <summary>Tiene PDF en el proveedor: existe allá con su id (una <c>Created</c>, <c>Stamped</c> o <c>StampRejected</c>). Una resuelta a mano
    /// no tiene id, así que no se puede pedir.</summary>
    public bool HasPdf =>
        ProviderInvoiceId is not null && Status is (InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected);

    /// <summary>Se puede preguntar al proveedor si está anulada (spec 2026-11-25 §1): existe allá con su id (una <c>Created</c>,
    /// <c>Stamped</c> o <c>StampRejected</c>). Una resuelta a mano no tiene id, así que no hay qué verificar.</summary>
    public bool IsAnnulmentVerifiable =>
        Status is (InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected) && ProviderInvoiceId is not null;

    /// <summary>La factura de un pedido (la suya o la de su flete).</summary>
    /// <param name="providerKey">El proveedor con que se pide; queda fijo en la fila.</param>
    /// <param name="timings">Los plazos que ese proveedor declara; se copian a la fila y la acompañan siempre.</param>
    public static Invoice PendingFor(
        Guid id,
        Guid tenantId,
        string providerKey,
        Guid connectionId,
        Guid orderId,
        InvoiceKind kind,
        string requestJson,
        long orderVersion,
        Guid createdBy,
        DateTimeOffset now,
        InvoiceTimings timings)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(kind, InvoiceKind.ProjectCharge);
        var invoice = NewPending(id, tenantId, providerKey, connectionId, kind, requestJson, orderVersion, createdBy, now, timings);
        invoice.OrderId = orderId;
        return invoice;
    }

    /// <summary>La factura de un Cobro de proyecto: sin pedido.</summary>
    /// <param name="providerKey">El proveedor con que se pide; queda fijo en la fila.</param>
    /// <param name="chargeVersion">La versión del cobro al armar la petición (<see cref="OrderVersion"/>).</param>
    /// <param name="timings">Los plazos que ese proveedor declara; se copian a la fila y la acompañan siempre.</param>
    public static Invoice PendingForProjectCharge(
        Guid id,
        Guid tenantId,
        string providerKey,
        Guid connectionId,
        Guid projectChargeId,
        string requestJson,
        long chargeVersion,
        Guid createdBy,
        DateTimeOffset now,
        InvoiceTimings timings)
    {
        var invoice = NewPending(
            id, tenantId, providerKey, connectionId, InvoiceKind.ProjectCharge, requestJson, chargeVersion, createdBy, now, timings);
        invoice.ProjectChargeId = projectChargeId;
        return invoice;
    }

    // Lo común de las dos fábricas; cada una pone después su único origen.
    private static Invoice NewPending(
        Guid id,
        Guid tenantId,
        string providerKey,
        Guid connectionId,
        InvoiceKind kind,
        string requestJson,
        long sourceVersion,
        Guid createdBy,
        DateTimeOffset now,
        InvoiceTimings timings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(providerKey.Length, ProviderKeyMaxLength);
        ArgumentNullException.ThrowIfNull(timings);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timings.SafeResendWindow, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timings.SendLease, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timings.MissingResolutionDelay, TimeSpan.Zero);
        return new Invoice
        {
            Id = id,
            TenantId = tenantId,
            ProviderKey = providerKey,
            ConnectionId = connectionId,
            StaleAfter = timings.SafeResendWindow,
            SendLease = timings.SendLease,
            MissingResolutionDelay = timings.MissingResolutionDelay,
            Kind = kind,
            Status = InvoiceStatus.Pending,
            IdempotencyKey = InvoiceIdempotencyKey.For(id),
            RequestJson = requestJson,
            OrderVersion = sourceVersion,
            CreatedBy = createdBy,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Se está por mandar la petición: cuenta el intento y reclama la fila durante <see cref="SendLease"/>. Antes anota el envío
    /// sin respuesta que la fila arrastre sin <see cref="UnansweredAt"/>, para que el resultado de éste no la rechace.</summary>
    public void BeginSend(DateTimeOffset now)
    {
        AdoptUnrecordedAttempt();
        Attempts++;
        SendingSince = now;
        UpdatedAt = now;
    }

    public bool IsBeingSent(DateTimeOffset now) => SendingSince is { } since && now - since < SendLease;

    /// <summary>La emisión se alargó (un reenvío por redondeo) mientras esta fila esperaba su turno: el reclamo cuenta desde ahora. No
    /// es un intento, y sin reclamo no hace nada.</summary>
    public void RenewClaim(DateTimeOffset now)
    {
        if (SendingSince is not null)
        {
            SendingSince = now;
            UpdatedAt = now;
        }
    }

    /// <summary>El proveedor rechazó los pagos por una diferencia de redondeo: se manda otra petición, así que lleva otra clave y cuenta como
    /// un intento nuevo. Sólo sin envíos sin respuesta: con uno, el proveedor pudo haber creado la primera y otra clave la duplicaría.</summary>
    public void ResendAdjusted(string requestJson, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        if (Status != InvoiceStatus.Pending || UnansweredAt is not null)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceStateInvalid, "Only a pending invoice that the provider has answered every time can be sent with other payments.");
        }

        RequestJson = requestJson;
        IdempotencyKey = InvoiceIdempotencyKey.For(Guid.CreateVersion7());
        ClearError();
        BeginSend(now);
    }

    /// <summary>La petición no llegó a salir (la de flete que espera a la del pedido, o una falla de configuración antes de enviar):
    /// sigue <c>Pending</c> sin quedar por confirmar y se suelta el reclamo. Un envío que sí salió y no tuvo respuesta va por
    /// <see cref="MarkUnanswered"/>.</summary>
    /// <param name="errorCode">Por qué falló este intento (<c>invoicing.invoice.*</c>), para que el pedido se lo diga a quien factura. Nulo
    /// conserva el que ya había: es la factura de flete que espera a la del pedido, que no falló por sí misma.</param>
    public void MarkTransient(string? errorCode, DateTimeOffset now)
    {
        if (errorCode is not null)
        {
            ErrorCode = Cap(errorCode, ErrorCodeMaxLength);
            ErrorDetail = null;
            ExpectedPaymentsTotal = null;
        }

        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>El envío salió y no se sabe si el proveedor creó la factura (timeout, red, 5xx, 429 o un servicio suyo caído): sigue
    /// <c>Pending</c> por confirmar, con el motivo, y se suelta el reclamo para que el reenvío mande los mismos bytes con la misma
    /// clave.</summary>
    /// <returns>Si es el primer envío sin respuesta de la fila (la que pasa a estar por confirmar).</returns>
    public bool MarkUnanswered(string errorCode, string? errorDetail, DateTimeOffset now)
    {
        var first = UnansweredAt is null;
        UnansweredAt ??= now;
        LastUnansweredAt = now;
        KeepPending(errorCode, errorDetail, now);
        return first;
    }

    /// <summary>
    /// El proveedor contestó un error. Sólo queda <c>Rejected</c> (y libera el pedido) si es un dato rechazado y no hay ningún envío anterior
    /// sin respuesta: una caída de servicio no dice si el documento quedó creado, y después de un envío sin respuesta el proveedor pudo haber
    /// creado la primera y contestar otra cosa al reenvío. En esos dos casos sigue <c>Pending</c> por confirmar.
    /// </summary>
    /// <param name="serviceOutage">Todos los errores son de servicio del proveedor.</param>
    /// <returns>Si quedó <c>Rejected</c>.</returns>
    public bool RecordRejection(
        string errorCode, string errorDetail, decimal? expectedPaymentsTotal, bool serviceOutage, DateTimeOffset now)
    {
        if (serviceOutage)
        {
            MarkUnanswered(errorCode, errorDetail, now);
            return false;
        }

        if (UnansweredAt is not null)
        {
            // El proveedor sí contestó este reenvío: LastUnansweredAt no se mueve.
            KeepPending(errorCode, errorDetail, now);
            ExpectedPaymentsTotal = expectedPaymentsTotal;
            return false;
        }

        MarkRejected(errorCode, errorDetail, expectedPaymentsTotal, now);
        return true;
    }

    /// <summary>Antes de reenviar, anota el envío anterior que quedó sin respuesta y sin registrar: uno cuyo reclamo venció sin resultado
    /// (el proceso murió o se cortó por un redespliegue) o el que la fila arrastra sin <see cref="UnansweredAt"/>.</summary>
    /// <returns>Si con esto la fila pasa a estar por confirmar por primera vez.</returns>
    public bool RecoverInterruptedSend(DateTimeOffset now)
    {
        if (Status != InvoiceStatus.Pending || IsBeingSent(now))
        {
            return false;
        }

        var adopted = AdoptUnrecordedAttempt();
        if (SendingSince is null)
        {
            return adopted;
        }

        var first = MarkUnanswered(InvoicingErrorCodes.InvoiceInterrupted, null, now);
        return adopted || first;
    }

    /// <summary>Por confirmar: <c>Pending</c>, nadie la está mandando y hay un envío sin respuesta, registrado
    /// (<see cref="UnansweredAt"/>), con el reclamo vencido sin resultado (<see cref="SendingSince"/>) o que sólo se ve por el motivo de
    /// la fila.</summary>
    public bool IsAwaitingConfirmation(DateTimeOffset now) =>
        Status == InvoiceStatus.Pending
        && (UnansweredAt is not null || SendingSince is not null || UnrecordedAttemptAt is not null)
        && !IsBeingSent(now);

    /// <summary>La puede resolver una persona: <c>Unknown</c>, o <c>Pending</c> que nadie está mandando.</summary>
    public bool IsResolvable(DateTimeOffset now) =>
        Status == InvoiceStatus.Unknown || (Status == InvoiceStatus.Pending && !IsBeingSent(now));

    /// <summary>Si la pantalla ofrece «Existe en el proveedor» / «No existe» (spec 2026-11-24 §5): una <c>Unknown</c> (también la <c>Pending</c>
    /// que ya pasó <see cref="StaleAfter"/> y que la próxima lectura del pedido expira) o una por confirmar. Es más estrecho que
    /// <see cref="IsResolvable"/>: una que nunca salió se puede resolver, pero ofrecerlo confunde.</summary>
    public bool OffersResolution(DateTimeOffset now) =>
        Status == InvoiceStatus.Unknown || IsStale(now) || IsAwaitingConfirmation(now);

    /// <summary>Se puede reenviar con la misma clave: <c>Pending</c>, nadie la está mandando y no ha pasado
    /// <see cref="StaleAfter"/>.</summary>
    public bool CanResend(DateTimeOffset now) =>
        Status == InvoiceStatus.Pending && !IsBeingSent(now) && now - CreatedAt <= StaleAfter;

    /// <summary>Desde cuándo se puede declarar que no existe, si todavía hay que esperar. <c>null</c> si no es resoluble o si ya se
    /// puede. Vale también para una <c>Unknown</c>: se reenvió poco antes de las 24 h, el proveedor puede seguir procesándola. Una sin ningún
    /// envío sin respuesta no tiene nada que esperar.</summary>
    public DateTimeOffset? MissingAvailableAt(DateTimeOffset now)
    {
        if (!IsResolvable(now))
        {
            return null;
        }

        // El reclamo vencido sin resultado es más reciente que el último envío sin respuesta registrado.
        var availableAt = (SendingSince ?? LastUnansweredAt ?? UnrecordedAttemptAt) + MissingResolutionDelay;
        return availableAt > now ? availableAt : null;
    }

    /// <summary>El proveedor la creó. Con CUFE ya salió a la DIAN (<c>Stamped</c>); sin él, <c>Created</c>.</summary>
    public void MarkCreated(string providerInvoiceId, string number, decimal total, string? cufe, DateTimeOffset now)
    {
        ProviderInvoiceId = Cap(providerInvoiceId, ProviderIdMaxLength);
        Number = Cap(number, NumberMaxLength);
        ProviderTotal = total;
        Cufe = string.IsNullOrWhiteSpace(cufe) ? null : Cap(cufe, CufeMaxLength);
        Status = Cufe is null ? InvoiceStatus.Created : InvoiceStatus.Stamped;
        ClearError();
        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>El proveedor respondió un error de validación: no la creó y el pedido queda sin marcar. El detalle es del proveedor, recortado y sin
    /// datos del cliente.</summary>
    public void MarkRejected(string errorCode, string errorDetail, decimal? expectedPaymentsTotal, DateTimeOffset now)
    {
        Status = InvoiceStatus.Rejected;
        ErrorCode = Cap(errorCode, ErrorCodeMaxLength);
        ErrorDetail = Cap(errorDetail, ErrorDetailMaxLength);
        ExpectedPaymentsTotal = expectedPaymentsTotal;
        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>Se descarta una fila que nunca se mandó (la del flete cuando la del pedido fue rechazada).</summary>
    public void MarkFailed(string errorCode, string errorDetail, DateTimeOffset now)
    {
        Status = InvoiceStatus.Failed;
        ErrorCode = Cap(errorCode, ErrorCodeMaxLength);
        ErrorDetail = Cap(errorDetail, ErrorDetailMaxLength);
        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>La DIAN la aceptó (o ya la había aceptado). Una <c>StampRejected</c> que se corrigió en el proveedor y se volvió a estampar
    /// también pasa por acá.</summary>
    public void MarkStamped(string? cufe, DateTimeOffset now)
    {
        EnsureCanStamp();
        Cufe = string.IsNullOrWhiteSpace(cufe) ? Cufe : Cap(cufe, CufeMaxLength);
        Status = InvoiceStatus.Stamped;
        ClearError();
        UpdatedAt = now;
    }

    public void MarkStampRejected(string errorCode, string errorDetail, DateTimeOffset now)
    {
        EnsureCanStamp();
        Status = InvoiceStatus.StampRejected;
        ErrorCode = Cap(errorCode, ErrorCodeMaxLength);
        ErrorDetail = Cap(errorDetail, ErrorDetailMaxLength);
        UpdatedAt = now;
    }

    /// <summary>La transición perezosa de §5.4: una <c>Pending</c> de más de <see cref="StaleAfter"/> pasa a <c>Unknown</c>, sin worker,
    /// al leerla o reintentarla. Una que se está mandando no expira (se resolvería con la petición en camino). El envío sin respuesta que
    /// tuviera se conserva: de él depende <see cref="MissingAvailableAt"/>. Devuelve si cambió.</summary>
    public bool ExpireIfStale(DateTimeOffset now)
    {
        if (!IsStale(now))
        {
            return false;
        }

        AdoptUnrecordedAttempt();
        if (SendingSince is { } deadSend)
        {
            UnansweredAt ??= deadSend;
            LastUnansweredAt = deadSend;
        }

        Status = InvoiceStatus.Unknown;
        SendingSince = null;
        UpdatedAt = now;
        return true;
    }

    /// <summary>La persona miró en el proveedor y la factura existe con ese número: queda <c>Created</c> (sin id del proveedor: no se puede estampar
    /// desde QEP).</summary>
    public void ResolveExists(string number, DateTimeOffset now)
    {
        EnsureResolvable(now);
        if (string.IsNullOrWhiteSpace(number))
        {
            throw new InvoicingDomainException(InvoicingErrorCodes.InvoiceStateInvalid, "The number of the invoice that exists at the provider is required.");
        }

        Number = Cap(number.Trim(), NumberMaxLength);
        Status = InvoiceStatus.Created;
        ClearError();
        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>La persona miró en el proveedor y no existe: <c>Failed</c>, el pedido queda libre para facturar de nuevo. Antes de
    /// <see cref="MissingResolutionDelay"/> desde el último envío sin respuesta es 422 <c>invoicing.invoice.resolve_too_early</c>.</summary>
    public void ResolveMissing(DateTimeOffset now)
    {
        EnsureResolvable(now);
        if (MissingAvailableAt(now) is { } availableAt)
        {
            throw new InvoiceResolveTooEarlyException(availableAt);
        }

        Status = InvoiceStatus.Failed;
        SendingSince = null;
        UpdatedAt = now;
    }

    /// <summary>QEP verificó en el proveedor que una persona la anuló o la borró allá (spec 2026-11-25 §1): <c>Annulled</c>, deja de ser
    /// vigente y el motivo viaja en <see cref="ErrorCode"/> (pisa el rechazo de la DIAN de una <c>StampRejected</c>). Conserva el id de
    /// el proveedor, el número, el CUFE y el total: es el registro de un documento que existió.</summary>
    /// <param name="deleted">El proveedor contestó que ya no existe; con <c>false</c>, que está anulada.</param>
    public void MarkAnnulled(bool deleted, DateTimeOffset now)
    {
        if (!IsAnnulmentVerifiable)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceStateInvalid, "Only an invoice that exists at the provider with its id can be marked as annulled.");
        }

        Status = InvoiceStatus.Annulled;
        ErrorCode = deleted ? InvoicingErrorCodes.InvoiceDeletedByProvider : InvoicingErrorCodes.InvoiceAnnulledByProvider;
        ErrorDetail = null;
        ExpectedPaymentsTotal = null;
        SendingSince = null;
        UpdatedAt = now;
    }

    public void MarkOrderChanged() => OrderChanged = true;

    // Un record imprimiría la petición (con el documento y la dirección del cliente) en cualquier log; esta clase no es un record, pero
    // el ToString por defecto sólo escribe el tipo: se deja explícito para que nadie lo «mejore».
    public override string ToString() => $"Invoice {{ Id = {Id}, Kind = {Kind}, Status = {Status} }}";

    // Una Pending con el motivo de un envío que salió y sin unanswered_at cuenta como intento sin respuesta; `unavailable` no entra porque
    // también lo deja uno que nunca salió. Los códigos guardados se comparan por razón, sea cual sea su prefijo. La razón anterior de
    // `provider_service` no se compara: la migración que mudó las facturas se detiene si hay una fila así sin unanswered_at. UpdatedAt es
    // el momento de ese envío mientras nadie la vuelva a tocar.
    private DateTimeOffset? UnrecordedAttemptAt =>
        Status == InvoiceStatus.Pending
        && UnansweredAt is null
        && SentRequestReasons.Any(code => InvoicingErrorCodes.SameReason(ErrorCode, code))
            ? UpdatedAt
            : null;

    private static readonly string[] SentRequestReasons =
    [
        InvoicingErrorCodes.InvoiceTimeout,
        InvoicingErrorCodes.InvoiceNetwork,
        InvoicingErrorCodes.InvoiceRateLimited,
        InvoicingErrorCodes.InvoiceProviderService,
    ];

    // Lo que ya no se reenvía solo: una Pending de más de StaleAfter que nadie está mandando.
    private bool IsStale(DateTimeOffset now) =>
        Status == InvoiceStatus.Pending && now - CreatedAt > StaleAfter && !IsBeingSent(now);

    private bool AdoptUnrecordedAttempt()
    {
        if (UnrecordedAttemptAt is not { } attemptedAt)
        {
            return false;
        }

        UnansweredAt = attemptedAt;
        LastUnansweredAt = attemptedAt;
        return true;
    }

    private void KeepPending(string errorCode, string? errorDetail, DateTimeOffset now)
    {
        ErrorCode = Cap(errorCode, ErrorCodeMaxLength);
        ErrorDetail = errorDetail is null ? null : Cap(errorDetail, ErrorDetailMaxLength);
        ExpectedPaymentsTotal = null;
        SendingSince = null;
        UpdatedAt = now;
    }

    private void EnsureResolvable(DateTimeOffset now)
    {
        if (!IsResolvable(now))
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceStateInvalid, "Only an unknown invoice, or a pending one that is not being sent, can be resolved.");
        }
    }

    private void EnsureCanStamp()
    {
        if (!CanStamp)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceStateInvalid, "Only an invoice created at the provider, not yet sent to the DIAN, can be stamped.");
        }
    }

    private void ClearError()
    {
        ErrorCode = null;
        ErrorDetail = null;
        ExpectedPaymentsTotal = null;
    }

    private static string Cap(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
}
