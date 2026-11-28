namespace Modules.Wms.Domain.Inbound;

/// <summary>Una línea de la orden de compra tal como estaba al abrir el documento (la foto que lee el puerto de Compras).</summary>
public sealed record InboundLineSnapshot(Guid SourceLineId, Guid? VariantId, string Code, string Name, decimal ExpectedQty);

/// <summary>Lo que faltó de una línea al cerrar. <c>ArrivedQty</c> es lo recibido más lo dañado: lo dañado llegó (spec T3a §12, Q1).</summary>
public sealed record InboundShortfall(Guid SourceLineId, Guid? VariantId, string Code, decimal ExpectedQty, decimal ArrivedQty, decimal ShortfallQty);

/// <summary>
/// El documento de entrada: la foto de una orden de compra en una bodega (spec T3a §5.2). Una recepción <c>Counting</c> no mueve
/// ninguna cantidad de aquí: sólo confirmar y resolver novedades las cambian, y <see cref="Touch"/> sube la versión una vez por
/// transacción que las cambió (la que manda <c>close</c>).
/// </summary>
public sealed class InboundDocument
{
    private readonly List<InboundDocumentLine> _lines = [];

    private InboundDocument()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    public string SourceNumber { get; private set; } = string.Empty;

    public string SupplierName { get; private set; } = string.Empty;

    public InboundDocumentStatus Status { get; private set; }

    public Guid OpenedBy { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public long Version { get; private set; }

    public IReadOnlyList<InboundDocumentLine> Lines => _lines;

    /// <summary>Nada llegó: ni recibido, ni en cuarentena, ni dañado, en ninguna línea.</summary>
    public bool NothingArrived => _lines.All(l => l.ReceivedQty == 0 && l.QuarantinedQty == 0 && l.DamagedQty == 0);

    /// <summary>Copia las líneas con su posición y se salta las de cantidad esperada 0 o negativa (rechazadas en Compras, spec §12 I2).</summary>
    public static InboundDocument Open(
        Guid tenantId,
        Guid ownerId,
        Guid warehouseId,
        string sourceType,
        Guid sourceId,
        string sourceNumber,
        string supplierName,
        IReadOnlyList<InboundLineSnapshot> lines,
        Guid openedBy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (sourceType != InboundSourceTypes.PurchaseOrder)
        {
            throw new ArgumentException($"Unsupported source type '{sourceType}'.", nameof(sourceType));
        }

        var document = new InboundDocument
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            OwnerId = ownerId,
            WarehouseId = warehouseId,
            SourceType = sourceType,
            SourceId = sourceId,
            SourceNumber = sourceNumber,
            SupplierName = supplierName,
            Status = InboundDocumentStatus.Open,
            OpenedBy = openedBy,
            OpenedAt = now.ToUniversalTime(),
            Version = 1,
        };
        var position = 0;
        foreach (var line in lines.Where(l => l.ExpectedQty > 0))
        {
            document._lines.Add(InboundDocumentLine.Create(document.Id, line, position++));
        }

        return document;
    }

    /// <summary>Una línea de una orden vinculada gana variante después de confirmarse (spec §12 I2): sólo se llenan las que no tenían.</summary>
    public void RefreshVariants(IReadOnlyDictionary<Guid, Guid> variantBySourceLine)
    {
        ArgumentNullException.ThrowIfNull(variantBySourceLine);
        foreach (var line in _lines.Where(l => l.VariantId is null))
        {
            if (variantBySourceLine.TryGetValue(line.SourceLineId, out var variantId))
            {
                line.AssignVariant(variantId);
            }
        }
    }

    public void EnsureOpen()
    {
        if (Status != InboundDocumentStatus.Open)
        {
            throw new WmsDomainException(WmsErrorCodes.DocumentInvalidTransition, "El documento de entrada ya está cerrado.");
        }
    }

    public void Close(Guid closedBy, DateTimeOffset now)
    {
        EnsureOpen();
        Status = InboundDocumentStatus.Closed;
        ClosedBy = closedBy;
        ClosedAt = now.ToUniversalTime();
        Version++;
    }

    /// <summary>Lo que faltó por línea (spec §12 Q1: lo dañado cuenta como llegado; lo que está en cuarentena, no).</summary>
    public IReadOnlyList<InboundShortfall> Shortfalls() =>
        _lines
            .Where(l => l.ShortfallQty > 0)
            .Select(l => new InboundShortfall(l.SourceLineId, l.VariantId, l.Code, l.ExpectedQty, l.ReceivedQty + l.DamagedQty, l.ShortfallQty))
            .ToList();

    public void AddReceived(Guid sourceLineId, decimal qty)
    {
        EnsureOpen();
        Line(sourceLineId).Adjust(received: Positive(qty));
    }

    public void AddQuarantined(Guid sourceLineId, decimal qty)
    {
        EnsureOpen();
        Line(sourceLineId).Adjust(quarantined: Positive(qty));
    }

    public void AddDamaged(Guid sourceLineId, decimal qty)
    {
        EnsureOpen();
        Line(sourceLineId).Adjust(damaged: Positive(qty));
    }

    public void MoveQuarantinedToReceived(Guid sourceLineId, decimal qty)
    {
        EnsureOpen();
        var amount = Positive(qty);
        Line(sourceLineId).Adjust(received: amount, quarantined: -amount);
    }

    /// <summary>Sale de la línea aun con el documento cerrado: el supervisor sigue resolviendo novedades después de cerrar (spec T3a §12 Q3).</summary>
    public void RemoveQuarantined(Guid sourceLineId, decimal qty)
    {
        Line(sourceLineId).Adjust(quarantined: -Positive(qty));
    }

    /// <summary>Sale de la línea aun con el documento cerrado: el supervisor sigue resolviendo novedades después de cerrar (spec T3a §12 Q3).</summary>
    public void RemoveDamaged(Guid sourceLineId, decimal qty)
    {
        Line(sourceLineId).Adjust(damaged: -Positive(qty));
    }

    /// <summary>Sube la versión una vez por transacción que cambió cantidades (la versión que manda <c>close</c>: una pantalla vieja
    /// recibe 412).</summary>
    public void Touch() => Version++;

    private InboundDocumentLine Line(Guid sourceLineId) =>
        _lines.SingleOrDefault(l => l.SourceLineId == sourceLineId)
        ?? throw new InvalidOperationException($"The inbound document has no line {sourceLineId}.");

    private static decimal Positive(decimal qty) =>
        qty > 0 ? qty : throw new ArgumentOutOfRangeException(nameof(qty), qty, "The quantity must be positive.");
}
