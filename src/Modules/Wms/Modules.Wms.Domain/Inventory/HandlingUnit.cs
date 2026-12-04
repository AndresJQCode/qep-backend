namespace Modules.Wms.Domain.Inventory;

/// <summary>Qué clase de unidad logística es. Se persiste por nombre (un valor nuevo va al final y con su <c>CHECK</c>); <c>Pallet</c>
/// llega con T3b.</summary>
public enum HandlingUnitKind
{
    Box,
    Pallet,
}

/// <summary>Spec T7 §5.3: <c>Building</c> (se le meten y sacan unidades en la estación), <c>Active</c> (cerrada con saldo: sólo se mueve
/// entera) y <c>Closed</c> (sin saldo, terminal; su código no se reutiliza). Se persiste por nombre.</summary>
public enum HandlingUnitStatus
{
    Building,
    Active,
    Closed,
}

/// <summary>
/// La placa (spec T7 §5.3, arquitectura §16.2): una unidad logística con un dueño y <b>una</b> ubicación. El código y el contrato dicen
/// <c>HandlingUnit</c>; la persona ve «Placa». El saldo vive en el ledger (<c>stock_balances.handling_unit_id</c>): este agregado no sabe
/// cuánto tiene, así que quien la cierra le dice si tiene saldo. Los ids son <see cref="Guid"/> blandos como en <see cref="StockKey"/>:
/// <c>Inventory</c> no ve <c>Warehousing</c>.
/// </summary>
public sealed class HandlingUnit
{
    public const string CodePrefix = "HU:";
    public const int CodeMaxLength = 32;
    public const int SourceTypeMaxLength = 32;

    /// <summary>T3b §5.1: el <c>source_type</c> de una placa de recepción; su <c>source_id</c> es la recepción (la sesión de conteo).</summary>
    public const string ReceiptSource = "Receipt";

    private HandlingUnit()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid OwnerId { get; private set; }

    /// <summary>D-9: <c>HU:</c> + los últimos 12 hex del id, en mayúsculas. Único por tenant.</summary>
    public string Code { get; private set; } = string.Empty;

    public HandlingUnitKind Kind { get; private set; }

    public HandlingUnitStatus Status { get; private set; }

    /// <summary>Una placa, una ubicación: quien la mueve entera la actualiza antes de llamar al ledger, que lo verifica.</summary>
    public Guid CurrentLocationId { get; private set; }

    /// <summary><c>OutboundOrder</c> en T7 (el pedido de salida que la empacó); <see cref="ReceiptSource"/> en T3b (la recepción que la
    /// armó).</summary>
    public string SourceType { get; private set; } = string.Empty;

    public Guid? SourceId { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public long Version { get; private set; }

    /// <summary>El empacador abre una caja en la estación: nace <c>Building</c>, vacía.</summary>
    public static HandlingUnit OpenBox(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid locationId,
        string sourceType,
        Guid? sourceId,
        Guid createdBy,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceType);
        if (locationId == Guid.Empty)
        {
            throw new ArgumentException("A handling unit lives in a location.", nameof(locationId));
        }

        var id = Guid.CreateVersion7();
        return new HandlingUnit
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            OwnerId = ownerId,
            Code = CodeOf(id),
            Kind = HandlingUnitKind.Box,
            Status = HandlingUnitStatus.Building,
            CurrentLocationId = locationId,
            SourceType = sourceType,
            SourceId = sourceId,
            CreatedBy = createdBy,
            CreatedAt = now,
            Version = 1,
        };
    }

    /// <summary>
    /// T3b §5.1: el operario arma una caja o un palet en el muelle mientras recibe. Nace <c>Building</c> y vacía: lo contado vive en
    /// <c>receipt_counts</c> hasta que la recepción se confirma, y recién ahí entra al saldo de la placa.
    /// </summary>
    public static HandlingUnit OpenForReceipt(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid dockLocationId,
        HandlingUnitKind kind,
        Guid receiptId,
        Guid createdBy,
        DateTimeOffset now)
    {
        if (receiptId == Guid.Empty)
        {
            throw new ArgumentException("A receipt handling unit belongs to a receipt.", nameof(receiptId));
        }

        var unit = OpenBox(tenantId, warehouseId, ownerId, dockLocationId, ReceiptSource, receiptId, createdBy, now);
        unit.Kind = kind;
        return unit;
    }

    /// <summary>
    /// T3b §5.1: al confirmar la recepción, una placa <c>Building</c> con saldo queda <c>Active</c> y una vacía, <c>Closed</c>; descartar
    /// la recepción la sella vacía. No reusa <see cref="CloseBox"/>: su nombre y su mensaje son del empaque.
    /// </summary>
    public void SealAfterReceipt(bool hasStock, DateTimeOffset now)
    {
        EnsureNotClosed();
        if (Status != HandlingUnitStatus.Building)
        {
            throw new WmsDomainException(
                WmsErrorCodes.HandlingUnitNotBuilding, "Esta placa ya se cerró con la recepción.");
        }

        if (hasStock)
        {
            Status = HandlingUnitStatus.Active;
            Version++;
            return;
        }

        Close(now);
    }

    /// <summary>D-9: el código legible y escaneable de una placa.</summary>
    public static string CodeOf(Guid id) => CodePrefix + id.ToString("N")[^12..].ToUpperInvariant();

    /// <summary>Meter o sacar unidades en el empaque sólo vale en una placa <c>Building</c>.</summary>
    public void EnsureCanTakeForPacking()
    {
        EnsureNotClosed();
        if (Status != HandlingUnitStatus.Building)
        {
            throw new WmsDomainException(
                WmsErrorCodes.HandlingUnitNotBuilding, "Esta placa ya está cerrada: no se le meten ni sacan unidades.");
        }
    }

    /// <summary>«Cerrar caja»: con saldo queda <c>Active</c>; vacía, <c>Closed</c>.</summary>
    public void CloseBox(bool hasStock, DateTimeOffset now)
    {
        EnsureCanTakeForPacking();
        if (hasStock)
        {
            Status = HandlingUnitStatus.Active;
            Version++;
            return;
        }

        Close(now);
    }

    /// <summary>Regla 3 de §16.2: una placa que queda sin saldo se cierra en la misma transacción. Una ya cerrada no cambia.</summary>
    public void CloseWhenEmpty(DateTimeOffset now)
    {
        if (Status != HandlingUnitStatus.Closed)
        {
            Close(now);
        }
    }

    /// <summary>La placa se mueve entera a otra ubicación (alistamiento, T7b).</summary>
    public void MoveTo(Guid locationId)
    {
        EnsureNotClosed();
        if (locationId == Guid.Empty)
        {
            throw new ArgumentException("A handling unit lives in a location.", nameof(locationId));
        }

        CurrentLocationId = locationId;
        Version++;
    }

    private void Close(DateTimeOffset now)
    {
        Status = HandlingUnitStatus.Closed;
        ClosedAt = now;
        Version++;
    }

    private void EnsureNotClosed()
    {
        if (Status == HandlingUnitStatus.Closed)
        {
            throw new WmsDomainException(WmsErrorCodes.HandlingUnitClosed, "Esta placa está cerrada y vacía: abre otra.");
        }
    }
}
