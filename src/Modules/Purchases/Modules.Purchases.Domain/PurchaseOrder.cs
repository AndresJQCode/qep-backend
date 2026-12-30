namespace Modules.Purchases.Domain;

/// <summary>
/// Una orden de compra a un proveedor externo del directorio. Se edita en <c>Draft</c>, se envía, el proveedor la
/// confirma (con ajustes por línea), se recibe; hasta antes de recibirla se puede cancelar. Toda mutación sube
/// <see cref="Version"/> (el <c>If-Match</c> del endpoint) y cada cambio de estado deja una entrada en el historial.
/// </summary>
public sealed class PurchaseOrder
{
    public const int NotesMaxLength = 2000;

    public const int MaxLines = 200;

    private const int CurrencyLength = 3;

    private readonly List<PurchaseOrderLine> _lines = [];

    private readonly List<PurchaseOrderHistoryEntry> _history = [];

    private readonly List<PurchaseOrderWithholding> _withholdings = [];

    // EF Core materializa por acá; Create es el único punto de entrada de código.
    private PurchaseOrder()
    {
        Number = string.Empty;
        Currency = string.Empty;
    }

    public PurchaseOrderId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Consecutivo por tenant (<c>OC-0001</c>); lo asigna Infrastructure.</summary>
    public string Number { get; private set; }

    /// <summary>FK blanda al directorio de proveedores: Guid y no un id tipado, como en el resto de módulos.</summary>
    public Guid SupplierId { get; private set; }

    /// <summary>
    /// Tenant mayorista detrás del proveedor, fijado al guardar el borrador (D-10). Con valor, la orden es vinculada: se
    /// envía como pedido al mayorista y la confirma su aprobación, no una persona.
    /// </summary>
    public Guid? SupplierTenantId { get; private set; }

    public bool IsLinked => SupplierTenantId is not null;

    /// <summary>Pedido que la orden creó en el tenant mayorista al enviarse; nulo antes de enviar.</summary>
    public Guid? LinkedOrderId { get; private set; }

    /// <summary>Número de ese pedido en el mayorista (<c>PED-0042</c>), para pintarlo sin cruzar tenants.</summary>
    public string? LinkedOrderNumber { get; private set; }

    /// <summary>ISO 4217 en mayúsculas. El dominio sólo valida la forma; el catálogo de monedas lo valida Application.</summary>
    public string Currency { get; private set; }

    public string? Notes { get; private set; }

    public PurchaseOrderStatus Status { get; private set; }

    /// <summary>True si al confirmar alguna línea no quedó <see cref="PurchaseOrderLineStatus.Unchanged"/>.</summary>
    public bool ConfirmedWithChanges { get; private set; }

    public Guid CreatedByMemberId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long Version { get; private set; }

    /// <summary>Resultado del último correo al proveedor; nulo mientras no haya habido intento.</summary>
    public PurchaseOrderEmailStatus? LastEmailStatus { get; private set; }

    /// <summary>Dirección a la que salió (o habría salido) ese correo, tal como estaba en el proveedor.</summary>
    public string? LastEmailTo { get; private set; }

    public DateTimeOffset? LastEmailAt { get; private set; }

    /// <summary>El correo al proveedor vale desde que la orden se envió, y se pierde al cancelarla.</summary>
    public bool CanEmailSupplier =>
        Status is PurchaseOrderStatus.Sent or PurchaseOrderStatus.Confirmed or PurchaseOrderStatus.Received;

    public IReadOnlyList<PurchaseOrderLine> Lines => _lines;

    /// <summary>Pasos del ciclo en orden cronológico, desde el <c>Draft</c> del alta.</summary>
    public IReadOnlyList<PurchaseOrderHistoryEntry> History => _history;

    /// <summary>
    /// Desglose de retenciones (nombre, base, %, monto) que llegó con la aprobación del mayorista (spec 2026-12-17 rama 1
    /// R1); vacío en una orden aprobada antes del cambio (R6).
    /// </summary>
    public IReadOnlyList<PurchaseOrderWithholding> Withholdings => _withholdings;

    /// <summary>
    /// Subtotal del envío del pedido del mayorista, sin IVA (spec 2026-12-17 rama 1 R1). Foto de la aprobación: se guarda,
    /// no se recalcula. Cero en una orden aprobada antes del cambio (R6).
    /// </summary>
    public decimal FreightSubtotal { get; private set; }

    /// <summary>IVA del envío; 0 cuando el pedido del mayorista tiene excedente de IVA.</summary>
    public decimal FreightTaxAmount { get; private set; }

    /// <summary>El pedido del mayorista tiene excedente de IVA: el encabezado lleva el IVA en 0 (R4).</summary>
    public bool VatSurplus { get; private set; }

    /// <summary>Total de las retenciones aplicadas por el pedido del mayorista.</summary>
    public decimal RetentionAmount { get; private set; }

    public static PurchaseOrder Create(
        Guid tenantId,
        string number,
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        string? notes,
        IReadOnlyList<PurchaseOrderLineDraft> lines,
        Guid memberId,
        DateTimeOffset now,
        bool withPrices = true,
        ManualCharges? charges = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);

        var order = new PurchaseOrder
        {
            Id = PurchaseOrderId.New(),
            TenantId = tenantId,
            Number = number,
            Status = PurchaseOrderStatus.Draft,
            CreatedByMemberId = memberId,
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1,
        };
        order.Apply(supplierId, supplierTenantId, currency, notes, lines, withPrices, charges);
        order.AppendHistory(PurchaseOrderStatus.Draft, memberId, now);
        return order;
    }

    /// <summary>
    /// Reemplaza proveedor, modo (vinculado o externo), moneda, notas y líneas (con ids nuevos). Sólo en <c>Draft</c>.
    /// <para>Spec 2026-12-18 (R1): el cuerpo es la orden entera, así que <paramref name="charges"/> nulo borra el envío y las
    /// retenciones que hubiera.</para>
    /// </summary>
    public void Replace(
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        string? notes,
        IReadOnlyList<PurchaseOrderLineDraft> lines,
        DateTimeOffset now,
        bool withPrices = true,
        ManualCharges? charges = null)
    {
        EnsureDraft();
        Apply(supplierId, supplierTenantId, currency, notes, lines, withPrices, charges);
        Touch(now);
    }

    /// <summary>
    /// Tarjeta 617: la línea de la orden que es del mismo producto que <paramref name="draft"/>, o <c>null</c> si no está. En una orden
    /// vinculada se empareja por la variante del mayorista (<see cref="PurchaseOrderLine.SupplierVariantId"/>) y en una externa por la
    /// variante propia (<see cref="PurchaseOrderLine.VariantId"/>): nunca por código.
    /// </summary>
    public PurchaseOrderLine? LineOf(PurchaseOrderLineDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return IsLinked
            ? _lines.FirstOrDefault(line => draft.Listing is { } listing && line.SupplierVariantId == listing.SupplierVariantId)
            : _lines.FirstOrDefault(line => draft.VariantId is { } variantId && line.VariantId == variantId);
    }

    /// <summary>
    /// Tarjeta 617: agrega un producto al borrador sin rehacer el resto. Si el producto ya está (<see cref="LineOf"/>) suma la cantidad
    /// a su línea y la deja con el costo que tenía (puede haberlo escrito una persona); si no, agrega una línea al final. Sube
    /// <see cref="Version"/> una vez y no toca notas, envío, retenciones ni las demás líneas, que conservan sus ids. <b>No usa
    /// <see cref="Replace"/></b>: ese camino rehace todas las líneas con ids nuevos y las vuelve a preciar. Sólo en <c>Draft</c>; la
    /// línea tiene que ser del modo de la orden (vinculada o externa).
    /// </summary>
    public void AddOrIncreaseLine(PurchaseOrderLineDraft line, DateTimeOffset now, bool withPrices = true)
    {
        ArgumentNullException.ThrowIfNull(line);
        EnsureDraft();
        if (!withPrices && !IsLinked)
        {
            // D-7: una externa exige costo; sin precio sólo existe en una vinculada.
            throw new ArgumentException("Una orden externa no puede guardarse sin precios.", nameof(withPrices));
        }

        EnsureLinesMatchMode(IsLinked, [line], nameof(line));
        if (LineOf(line) is { } existing)
        {
            existing.AddQuantity(line.Quantity);
        }
        else
        {
            _lines.Add(PurchaseOrderLine.From(line, withPrices));
        }

        Touch(now);
    }

    /// <summary>
    /// Anota cómo salió el correo al proveedor. No es un cambio de la orden: no sube <see cref="Version"/> (un reenvío no
    /// puede dejar a otro miembro con un <c>If-Match</c> viejo) ni <see cref="UpdatedAt"/>.
    /// </summary>
    public void RecordEmail(PurchaseOrderEmailStatus status, string? to, DateTimeOffset at)
    {
        if (!CanEmailSupplier)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.EmailNotAllowed,
                "El correo al proveedor sólo vale en una orden enviada, confirmada o recibida.");
        }

        LastEmailStatus = status;
        LastEmailTo = to;
        LastEmailAt = at;
    }

    /// <summary>Borrar es definitivo y sólo vale para un borrador.</summary>
    public void EnsureDeletable() => EnsureDraft();

    /// <summary>Envío de una orden externa: el proveedor la recibe por fuera (PDF) y alguien registra su respuesta.</summary>
    public void Send(Guid memberId, DateTimeOffset now)
    {
        if (IsLinked)
        {
            throw new InvalidOperationException("Una orden vinculada se envía con SendToWholesaler.");
        }

        MoveTo(PurchaseOrderStatus.Sent, PurchaseOrderAction.Send, memberId, now);
    }

    /// <summary>
    /// Envía una orden externa y, si todas las líneas traen cantidad y costo, la confirma tal cual se pidió (ajuste
    /// <see cref="PurchasesSettings.AutoConfirmOnSend"/>). Devuelve <c>true</c> si quedó <c>Confirmed</c> y <c>false</c> si
    /// quedó <c>Sent</c>: una línea sin cantidad o sin costo no se inventa, la orden se confirma a mano. Una orden vinculada
    /// lanza lo mismo que <see cref="Send"/>.
    /// </summary>
    public bool SendAutoConfirmed(Guid memberId, DateTimeOffset now)
    {
        Send(memberId, now);
        if (_lines.Any(line => line.Quantity is null || line.UnitCost is null))
        {
            return false;
        }

        Confirm(
            _lines.Select(line => new PurchaseOrderLineConfirmation(line.Id, line.Quantity!.Value, line.UnitCost!.Value)).ToList(),
            memberId,
            now);
        return true;
    }

    /// <summary>
    /// Envío de una orden vinculada, ya con el pedido creado en el mayorista. Las líneas pasan a ser las del pedido, con
    /// sus ids (D-8): en un reintento después de que el pedido ya existía, la orden adopta lo que el pedido guardó.
    /// Con <paramref name="withPrices"/> en <c>false</c> (lista oculta, spec 2026-11-19) las adopta sin montos: el precio
    /// del pedido no se copia de vuelta, y llega con la aprobación.
    /// </summary>
    public void SendToWholesaler(
        Guid linkedOrderId,
        string linkedOrderNumber,
        IReadOnlyList<LinkedLineSnapshot> lines,
        Guid memberId,
        DateTimeOffset now,
        bool withPrices = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(linkedOrderNumber);
        EnsureLinked();
        EnsureAllowed(PurchaseOrderAction.Send);
        if (lines.Count == 0)
        {
            throw new PurchasesDomainException(PurchasesErrorCodes.Empty, "La orden necesita al menos una línea.");
        }

        LinkedOrderId = linkedOrderId;
        LinkedOrderNumber = linkedOrderNumber;
        _lines.Clear();
        _lines.AddRange(lines.Select(line => PurchaseOrderLine.From(line, withPrices)));
        MoveTo(PurchaseOrderStatus.Sent, PurchaseOrderAction.Send, memberId, now);
    }

    /// <summary>
    /// Aplica las líneas finales del pedido que aprobó el mayorista (D-21) y confirma la orden. Sólo actúa sobre una orden
    /// vinculada en <c>Sent</c>: repetir el evento, o recibirlo con la orden cancelada, devuelve false y no cambia nada.
    /// El historial lo firma el mayorista (<see cref="Guid.Empty"/>, D-19).
    /// <para>Spec 2026-12-17 rama 1 (R2/R6): <paramref name="header"/> es la foto de los totales del pedido (envío,
    /// excedente de IVA, retenciones y desglose) que llega con el evento; nula en un evento publicado antes del cambio,
    /// y la orden queda con envío y retenciones en 0.</para>
    /// <para>Tarjeta 941: <paramref name="removedReasons"/> son los motivos de las líneas que el mayorista quitó, por id de
    /// línea; un id ajeno o de una línea que sí llegó se ignora.</para>
    /// </summary>
    public bool ApplyWholesalerApproval(
        IReadOnlyList<WholesalerFinalLine> lines,
        DateTimeOffset now,
        WholesalerApprovalHeader? header = null,
        IReadOnlyDictionary<Guid, string>? removedReasons = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!IsLinked || Status != PurchaseOrderStatus.Sent)
        {
            return false;
        }

        var pending = _lines.ToDictionary(line => line.Id);
        var added = new List<PurchaseOrderLine>();
        foreach (var final in lines)
        {
            // Un id que no es de la orden, o que ya se usó, es una línea que el mayorista agregó.
            if (final.SourceLineId is { } sourceId && pending.Remove(sourceId, out var line))
            {
                line.Confirm(final.Quantity, final.UnitCost, final.UnitPrice, final.ChangeReason);
            }
            else
            {
                added.Add(PurchaseOrderLine.Added(final));
            }
        }

        foreach (var dropped in pending.Values)
        {
            dropped.Confirm(0m, dropped.UnitCost, changeReason: removedReasons?.GetValueOrDefault(dropped.Id));
        }

        _lines.AddRange(added);
        ConfirmedWithChanges = _lines.Any(line => line.Status != PurchaseOrderLineStatus.Unchanged);
        Status = PurchaseOrderStatus.Confirmed;
        // Spec 2026-12-17 rama 1 (R2/R6): la foto de los totales que trae la aprobación. Un evento publicado antes del
        // cambio no la trae: la orden queda con envío y retenciones en 0.
        header ??= WholesalerApprovalHeader.Empty;
        FreightSubtotal = header.FreightSubtotal;
        FreightTaxAmount = header.FreightTaxAmount;
        VatSurplus = header.VatSurplus;
        RetentionAmount = header.RetentionAmount;
        _withholdings.Clear();
        for (var index = 0; index < header.Withholdings.Count; index++)
        {
            _withholdings.Add(new PurchaseOrderWithholding(header.Withholdings[index], index));
        }

        AppendHistory(PurchaseOrderStatus.Confirmed, Guid.Empty, now);
        Touch(now);
        return true;
    }

    /// <summary>
    /// El mayorista anuló el pedido: la orden se cancela desde cualquier estado salvo <c>Received</c> (D-21). Ya recibida o
    /// ya cancelada devuelve false y no cambia nada; una orden externa también (ruling X8c: el evento de un mayorista no toca
    /// lo que no es suyo).
    /// </summary>
    public bool ApplyWholesalerCancellation(DateTimeOffset now)
    {
        if (!IsLinked || Status is PurchaseOrderStatus.Received or PurchaseOrderStatus.Cancelled)
        {
            return false;
        }

        Status = PurchaseOrderStatus.Cancelled;
        AppendHistory(PurchaseOrderStatus.Cancelled, Guid.Empty, now);
        Touch(now);
        return true;
    }

    /// <summary>
    /// Líneas confirmadas de una orden vinculada que todavía no tienen variante en el catálogo propio. Las rechazadas no
    /// se compran, así que no hacen falta.
    /// </summary>
    public IReadOnlyList<PurchaseOrderLine> LinesNeedingCatalog() =>
        IsLinked && Status == PurchaseOrderStatus.Confirmed
            ? _lines.Where(line => line.ConfirmedQuantity > 0m && line.VariantId is null).ToList()
            : [];

    /// <summary>
    /// Enlaza una línea con la variante del catálogo propio que se encontró o se creó. No sube <see cref="Version"/>: es
    /// efecto del sistema dentro de la misma transacción que la confirmación. Sólo en una orden vinculada confirmada (ruling
    /// X8c); fuera de eso devuelve false y no cambia nada.
    /// </summary>
    public bool LinkLineToCatalog(Guid lineId, Guid variantId, bool created)
    {
        var line = _lines.FirstOrDefault(candidate => candidate.Id == lineId)
            ?? throw new ArgumentException($"La línea '{lineId}' no es de la orden.", nameof(lineId));
        if (!IsLinked || Status != PurchaseOrderStatus.Confirmed)
        {
            return false;
        }

        line.LinkToCatalog(variantId, created);
        return true;
    }

    /// <summary>
    /// Registra lo que confirmó el proveedor. El cuerpo trae cada línea de la orden exactamente una vez; si falta una, se
    /// repite o trae una ajena, nada cambia (ni el estado ni la versión).
    /// </summary>
    public void Confirm(IReadOnlyList<PurchaseOrderLineConfirmation> lines, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        EnsureAllowed(PurchaseOrderAction.Confirm);

        var byId = lines
            .GroupBy(line => line.LineId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var matches = lines.Count == _lines.Count
            && byId.Count == _lines.Count
            && _lines.All(line => byId.ContainsKey(line.Id));
        if (!matches)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.ConfirmLinesMismatch,
                "La confirmación tiene que traer cada línea de la orden una sola vez.");
        }

        foreach (var line in _lines)
        {
            var confirmation = byId[line.Id][0];
            line.Confirm(confirmation.ConfirmedQuantity, confirmation.ConfirmedUnitCost);
        }

        ConfirmedWithChanges = _lines.Any(line => line.Status != PurchaseOrderLineStatus.Unchanged);
        MoveTo(PurchaseOrderStatus.Confirmed, PurchaseOrderAction.Confirm, memberId, now);
    }

    /// <summary>
    /// Tarjeta 613: las líneas por vincular de una orden vinculada confirmada: confirmadas (cantidad mayor que 0) y sin producto
    /// propio, sea porque no tienen variante o porque la que tenían ya no existe. Las rechazadas no cuentan y una orden externa no
    /// tiene ninguna. Recibe qué variantes propias existen porque el dominio no ve el catálogo. Es la única definición: el detalle,
    /// recibir y vincular la usan.
    /// </summary>
    public IReadOnlyList<PurchaseOrderLine> UnlinkedLines(IReadOnlySet<Guid> ownVariantIds)
    {
        ArgumentNullException.ThrowIfNull(ownVariantIds);
        return IsLinked && Status == PurchaseOrderStatus.Confirmed
            ? _lines.Where(line => IsUnlinked(line, ownVariantIds)).ToList()
            : [];
    }

    /// <summary>
    /// Tarjeta 613: vincula una línea por vincular con un producto propio y, en la misma operación, resuelve las demás líneas por
    /// vincular que tengan el mismo producto del proveedor. <paramref name="created"/> marca sólo la línea pedida: es un producto,
    /// no uno por línea. Sube <see cref="Version"/> una vez y no escribe historial (el estado no cambia). Una línea que ya tiene
    /// producto propio no se toca, y si ninguna cambia la versión tampoco.
    /// </summary>
    public void LinkSupplierProduct(
        Guid lineId, Guid variantId, bool created, IReadOnlySet<Guid> ownVariantIds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ownVariantIds);
        var line = _lines.FirstOrDefault(candidate => candidate.Id == lineId)
            ?? throw new ArgumentException($"La línea '{lineId}' no es de la orden.", nameof(lineId));
        if (!IsLinked || Status != PurchaseOrderStatus.Confirmed || line.ConfirmedQuantity is not > 0m)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.InvalidTransition,
                "Sólo se vincula una línea confirmada de una orden vinculada confirmada.");
        }

        var changed = false;
        foreach (var candidate in UnlinkedLines(ownVariantIds))
        {
            var same = candidate.Id == lineId
                || (line.SupplierVariantId is { } supplierVariantId && candidate.SupplierVariantId == supplierVariantId);
            if (!same)
            {
                continue;
            }

            candidate.LinkToCatalog(variantId, created && candidate.Id == lineId);
            changed = true;
        }

        if (changed)
        {
            Touch(now);
        }
    }

    /// <summary>
    /// Tarjeta 619: separar productos emparejados sólo por código (CA-5). Pasa a otra variante propia las líneas que son de
    /// <paramref name="fromVariantId"/> <b>y</b> de uno de los productos del proveedor de <paramref name="targets"/> (producto del
    /// proveedor → variante propia nueva), y las deja como no creadas por la orden. Sólo en una orden <c>Confirmed</c> (vinculada o con el mayorista ya
    /// eliminado, que conserva sus líneas): en una recibida el stock ya entró con esa variante y no se mueve. No toca cantidades, costos ni las demás líneas. Sube
    /// <see cref="Version"/> una vez; devuelve <c>false</c> y no cambia nada si no hay una línea que coincida.
    /// </summary>
    public bool MoveLinesToVariants(Guid fromVariantId, IReadOnlyDictionary<Guid, Guid> targets, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(targets);
        // No exige IsLinked: si el mayorista se eliminó (ReleaseSupplierTenant) la orden conserva estado y líneas con su
        // SupplierVariantId, y se identifica la línea por ese campo.
        if (Status != PurchaseOrderStatus.Confirmed)
        {
            return false;
        }

        var changed = false;
        foreach (var line in _lines)
        {
            if (line.VariantId == fromVariantId
                && line.SupplierVariantId is { } supplierVariantId
                && targets.TryGetValue(supplierVariantId, out var target))
            {
                line.LinkToCatalog(target, created: false);
                changed = true;
            }
        }

        if (changed)
        {
            Touch(now);
        }

        return changed;
    }

    /// <summary>
    /// Recibir a mano. Última red de la tarjeta 613: una orden con líneas sin variante propia no se recibe (el handler ya respondió
    /// antes, con la comprobación completa contra el catálogo).
    /// </summary>
    public void Receive(Guid memberId, DateTimeOffset now)
    {
        if (LinesNeedingCatalog().Count > 0)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.LinesUnlinked,
                "La orden tiene líneas por vincular: vincúlalas antes de recibirla.");
        }

        MoveTo(PurchaseOrderStatus.Received, PurchaseOrderAction.Receive, memberId, now);
    }

    /// <summary>
    /// La recepción que llega del cierre del documento de entrada en el WMS (tarjeta 613, CA-5): la mercancía ya se contó, así que
    /// no pasa por la guarda de líneas por vincular de <see cref="Receive"/>. Una línea sin vincular viaja con variante nula y no
    /// suma stock.
    /// </summary>
    public void ReceiveFromWarehouse(Guid memberId, DateTimeOffset now) =>
        MoveTo(PurchaseOrderStatus.Received, PurchaseOrderAction.Receive, memberId, now);

    public void Cancel(Guid memberId, DateTimeOffset now) =>
        MoveTo(PurchaseOrderStatus.Cancelled, PurchaseOrderAction.Cancel, memberId, now);

    /// <summary>
    /// Lo que el estado permite, en el orden del contrato. No mira permisos: sin <c>purchases.order.manage</c> la
    /// respuesta HTTP lo vacía (D-4).
    /// </summary>
    public IReadOnlyList<PurchaseOrderAction> AllowedActions() => IsLinked ? LinkedAllowedActions() : Status switch
    {
        PurchaseOrderStatus.Draft =>
            [PurchaseOrderAction.Edit, PurchaseOrderAction.Delete, PurchaseOrderAction.Send, PurchaseOrderAction.Cancel],
        PurchaseOrderStatus.Sent => [PurchaseOrderAction.Confirm, PurchaseOrderAction.Cancel],
        PurchaseOrderStatus.Confirmed => [PurchaseOrderAction.Receive, PurchaseOrderAction.Cancel],
        _ => [],
    };

    /// <summary>
    /// False en una orden vinculada que nació sin precio y todavía no la aprobó el mayorista (D-11): alguna línea no tiene
    /// subtotal. Se deriva, no se guarda. Una externa siempre tiene precio (D-7).
    /// </summary>
    public bool HasPrices => _lines.All(line => line.Subtotal is not null);

    /// <summary>
    /// Totales efectivos (D-5): con lo confirmado en las líneas que lo tienen. Nulo si falta algún precio.
    /// <para>Spec 2026-12-17 rama 1 (R3/R4): también lleva la foto de envío y retenciones que llegó con la aprobación.
    /// Con excedente de IVA el IVA del encabezado y el del envío quedan en 0, igual como llegaron (las líneas conservan
    /// el suyo).</para>
    /// </summary>
    public PurchaseOrderTotals? Totals()
    {
        if (!_lines.All(line => line.Subtotal is not null && line.Tax is not null))
        {
            return null;
        }

        var lines = PurchaseOrderMath.Sum(_lines.Select(line => (line.Subtotal!.Value, line.Tax!.Value)));
        // Spec 2026-12-17 rama 1 (R4): con excedente de IVA el encabezado ignora el impuesto de cada línea entero, y el
        // del envío también, igual como lo reporta el pedido del mayorista.
        var tax = VatSurplus ? 0m : lines.Tax;
        var freightTax = VatSurplus ? 0m : FreightTaxAmount;
        return new PurchaseOrderTotals(
                lines.Subtotal,
                tax,
                lines.Subtotal + tax + FreightSubtotal + freightTax,
                FreightSubtotal,
                freightTax,
                VatSurplus,
                RetentionAmount)
        {
            Withholdings = [.. _withholdings.Select(withholding => new WholesalerWithholding(
                withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount))],
        };
    }

    /// <summary>
    /// Totales con lo pedido, sin importar lo confirmado. Nulo si el pedido no tuvo precio: una orden que nació sin precio no
    /// tiene total pedido, ni siquiera después de aprobarse.
    /// </summary>
    public PurchaseOrderTotals? RequestedTotals() =>
        _lines.All(line => line.RequestedSubtotal is not null && line.RequestedTax is not null)
            ? WithRequestedFreight(PurchaseOrderMath.Sum(_lines.Select(line => (line.RequestedSubtotal!.Value, line.RequestedTax!.Value))))
            : null;

    // DECISIÓN (spec 2026-12-18): en una externa el envío escrito es parte de lo pedido (no lo cambia la confirmación), así que el
    // total pedido lo incluye y un borrador sin confirmar sigue teniendo pedido = total. En una vinculada el envío llega con la
    // aprobación y no estaba en lo pedido. Las retenciones restan del neto, no del total.
    private PurchaseOrderTotals WithRequestedFreight(PurchaseOrderTotals lines) =>
        IsLinked
            ? lines
            : lines with { Total = lines.Total + FreightSubtotal + FreightTaxAmount };

    // D-13: la confirmación la hace la aprobación del mayorista, y la cancelación después de confirmar también es suya.
    private IReadOnlyList<PurchaseOrderAction> LinkedAllowedActions() => Status switch
    {
        PurchaseOrderStatus.Draft =>
            [PurchaseOrderAction.Edit, PurchaseOrderAction.Delete, PurchaseOrderAction.Send, PurchaseOrderAction.Cancel],
        PurchaseOrderStatus.Sent => [PurchaseOrderAction.Cancel],
        PurchaseOrderStatus.Confirmed => [PurchaseOrderAction.Receive],
        _ => [],
    };

    private void Apply(
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        string? notes,
        IReadOnlyList<PurchaseOrderLineDraft> lines,
        bool withPrices,
        ManualCharges? charges)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            throw new PurchasesDomainException(PurchasesErrorCodes.Empty, "La orden necesita al menos una línea.");
        }

        // Application arma los borradores según el modo; uno mezclado es un error de programación, no del usuario.
        var linked = supplierTenantId is not null;
        if (!withPrices && !linked)
        {
            // D-7: una externa exige costo; sin precio sólo existe en una vinculada.
            throw new ArgumentException("Una orden externa no puede guardarse sin precios.", nameof(withPrices));
        }

        EnsureLinesMatchMode(linked, lines, nameof(lines));

        // Spec 2026-12-18 (R4): el envío y las retenciones de una vinculada vienen sólo de la aprobación del mayorista; Application
        // los rechaza con 422 antes de llegar acá, así que esto es un error de programación.
        if (linked && charges is not null)
        {
            throw new ArgumentException("Una orden vinculada recibe el envío y las retenciones del mayorista, no se escriben.", nameof(charges));
        }

        var normalizedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedCurrency.Length != CurrencyLength || !normalizedCurrency.All(char.IsAsciiLetterUpper))
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.InvalidCurrency,
                "La moneda tiene que ser un código ISO 4217 de tres letras.");
        }

        SupplierId = supplierId;
        SupplierTenantId = supplierTenantId;
        Currency = normalizedCurrency;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        _lines.Clear();
        _lines.AddRange(lines.Select(line => PurchaseOrderLine.From(line, withPrices)));
        ApplyCharges(charges);
    }

    // Application arma los borradores según el modo; uno mezclado es un error de programación, no del usuario. Lo comparten
    // Apply (el reemplazo entero) y AddOrIncreaseLine (una línea).
    private static void EnsureLinesMatchMode(bool linked, IEnumerable<PurchaseOrderLineDraft> lines, string parameterName)
    {
        if (lines.Any(line => linked ? line.Listing is null || line.VariantId is not null : line.Listing is not null || line.VariantId is null))
        {
            throw new ArgumentException(
                linked
                    ? "Una orden vinculada lleva la lista del mayorista en cada línea y ninguna variante propia."
                    : "Una orden externa lleva la variante en cada línea y ninguna lista de mayorista.",
                parameterName);
        }
    }

    // Spec 2026-12-18 (R2): lo escrito se guarda tal cual y la retención total es la suma de los montos. Sin excedente de IVA.
    private void ApplyCharges(ManualCharges? charges)
    {
        FreightSubtotal = charges?.FreightSubtotal ?? 0m;
        FreightTaxAmount = charges?.FreightTax ?? 0m;
        VatSurplus = false;
        RetentionAmount = charges?.Withholdings.Sum(withholding => withholding.Amount) ?? 0m;
        _withholdings.Clear();
        for (var index = 0; index < (charges?.Withholdings.Count ?? 0); index++)
        {
            _withholdings.Add(new PurchaseOrderWithholding(charges!.Withholdings[index], index));
        }
    }

    private static bool IsUnlinked(PurchaseOrderLine line, IReadOnlySet<Guid> ownVariantIds) =>
        line.ConfirmedQuantity > 0m && (line.VariantId is not { } variantId || !ownVariantIds.Contains(variantId));

    private void EnsureDraft()
    {
        if (Status != PurchaseOrderStatus.Draft)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.NotDraft,
                "Sólo se puede editar o borrar una orden en borrador.");
        }
    }

    /// <summary>
    /// Spec 2026-12-09 §2.5: el mayorista detrás del proveedor se eliminó, así que la orden deja de ser vinculada y sigue el flujo
    /// externo. <see cref="LinkedOrderNumber"/> y las líneas no cambian: son foto de lo que se envió, y sin el vínculo nadie los
    /// sigue. Sube <see cref="Version"/>. Sin vínculo no cambia nada y devuelve <c>false</c>.
    /// </summary>
    public bool ReleaseSupplierTenant(DateTimeOffset now)
    {
        if (SupplierTenantId is null && LinkedOrderId is null)
        {
            return false;
        }

        SupplierTenantId = null;
        LinkedOrderId = null;
        Touch(now);
        return true;
    }

    private void EnsureLinked()
    {
        if (!IsLinked)
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.SupplierNotLinked,
                "La orden no es de un proveedor vinculado.");
        }
    }

    // Última red (D-1): el handler compara con AllowedActions antes y responde 409; esto sólo frena a quien no lo hizo.
    private void EnsureAllowed(PurchaseOrderAction action)
    {
        if (!AllowedActions().Contains(action))
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.InvalidTransition,
                $"La orden en estado {Status} no admite esa acción.");
        }
    }

    private void MoveTo(PurchaseOrderStatus status, PurchaseOrderAction action, Guid memberId, DateTimeOffset now)
    {
        EnsureAllowed(action);
        Status = status;
        AppendHistory(status, memberId, now);
        Touch(now);
    }

    private void AppendHistory(PurchaseOrderStatus status, Guid memberId, DateTimeOffset now) =>
        _history.Add(new PurchaseOrderHistoryEntry(status, now, memberId) { Sequence = _history.Count + 1 });

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }
}
