namespace Modules.Wms.Domain.Outbound;

/// <summary>
/// La regla de una fuente de pedidos para una empresa (spec T5 §5.1, decisión O-2): si el pedido se libera solo o a mano, y si la asignación
/// la hace la estrategia o el supervisor. Sin fila, la fuente es <c>Manual</c>/<c>Supervisor</c>: el comportamiento de DA-05.
/// </summary>
public sealed class OutboundRule
{
    private OutboundRule()
    {
    }

    public Guid TenantId { get; private set; }

    public string Source { get; private set; } = string.Empty;

    public OutboundReleaseMode ReleaseMode { get; private set; }

    public OutboundAllocationMode AllocationMode { get; private set; }

    /// <summary>La bodega que recibe lo que se libera solo; nula es «la principal en el momento de liberar».</summary>
    public Guid? WarehouseId { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Lo que vale cuando no hay fila: ni libera ni asigna solo.</summary>
    public static OutboundRule DefaultFor(Guid tenantId, string source) =>
        new()
        {
            TenantId = tenantId,
            Source = source,
            ReleaseMode = OutboundReleaseMode.Manual,
            AllocationMode = OutboundAllocationMode.Supervisor,
        };

    public static OutboundRule Create(
        Guid tenantId,
        string source,
        OutboundReleaseMode releaseMode,
        OutboundAllocationMode allocationMode,
        Guid? warehouseId,
        Guid? principalWarehouseId,
        DateTimeOffset now)
    {
        if (!OutboundSources.TryParse(source, out var known))
        {
            throw new ArgumentException($"'{source}' is not an outbound source.", nameof(source));
        }

        EnsureResolvable(releaseMode, warehouseId, principalWarehouseId);
        return new OutboundRule
        {
            TenantId = tenantId,
            Source = known,
            ReleaseMode = releaseMode,
            AllocationMode = allocationMode,
            WarehouseId = warehouseId,
            Version = 1,
            UpdatedAt = now,
        };
    }

    public void Update(
        OutboundReleaseMode releaseMode,
        OutboundAllocationMode allocationMode,
        Guid? warehouseId,
        Guid? principalWarehouseId,
        DateTimeOffset now)
    {
        EnsureResolvable(releaseMode, warehouseId, principalWarehouseId);
        ReleaseMode = releaseMode;
        AllocationMode = allocationMode;
        WarehouseId = warehouseId;
        UpdatedAt = now;
        Version++;
    }

    /// <summary>Una regla <c>Auto</c> necesita una bodega que resolver: la indicada o, si no, la principal activa.</summary>
    public static void EnsureResolvable(OutboundReleaseMode releaseMode, Guid? warehouseId, Guid? principalWarehouseId)
    {
        if (releaseMode == OutboundReleaseMode.Auto && warehouseId is null && principalWarehouseId is null)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OutboundRuleInvalid,
                "La liberación automática necesita una bodega: indícala o activa una bodega principal.");
        }
    }

    /// <summary>La bodega a la que va lo que se libera solo; nula si no hay ninguna (el pedido queda sin liberar).</summary>
    public Guid? ResolveWarehouse(Guid? principalWarehouseId) => WarehouseId ?? principalWarehouseId;
}
