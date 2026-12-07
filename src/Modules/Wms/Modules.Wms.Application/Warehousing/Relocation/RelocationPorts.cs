using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación de placas) §3.5.

public interface IRelocationProposalRepository
{
    void Add(RelocationProposal proposal);

    /// <summary>Rastreada y con sus movimientos: la que aprueba o descarta.</summary>
    Task<RelocationProposal?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken);

    /// <summary>Para el <c>GET</c>, que no escribe.</summary>
    Task<RelocationProposal?> FindUntrackedAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken);
}

/// <summary>Una fila de <c>stock_balances</c> con existencias.</summary>
public sealed record RelocationBalanceFact(
    Guid LocationId, Guid OwnerId, Guid VariantId, Guid? LotId, string Status, Guid? HandlingUnitId, decimal OnHand, decimal Reserved);

/// <summary>Las líneas de picking de una variante desde una ubicación en la ventana y la fecha de la primera (§6.4).</summary>
public sealed record RelocationPickFact(Guid VariantId, Guid LocationId, int Lines, DateTimeOffset FirstAt);

/// <summary>Una línea abierta de una tarea abierta.</summary>
public sealed record RelocationOpenTaskLineFact(Guid FromLocationId, Guid? ToLocationId, Guid? VariantId, Guid? HandlingUnitId);

public sealed record RelocationLocationFact(Guid Id, bool AllowsPicking, IReadOnlyList<string> StorageClasses);

public sealed record RelocationVariantFact(Guid VariantId, string? StorageClass, decimal? WeightKg, decimal? VolumeM3);

/// <summary>
/// Lecturas de la reubicación: SQL sin rastreo, una consulta por conjunto (nunca una por ubicación ni por variante), todo por tenant
/// y bodega.
/// </summary>
public interface IRelocationReadStore
{
    Task<IReadOnlyList<RelocationBalanceFact>> ListBalancesAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>La ventana es <c>[windowFrom, windowTo)</c>.</summary>
    Task<IReadOnlyList<RelocationPickFact>> ListPickLinesAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset windowFrom, DateTimeOffset windowTo, CancellationToken cancellationToken);

    Task<IReadOnlyList<RelocationOpenTaskLineFact>> ListOpenTaskLinesAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    Task<IReadOnlyList<RelocationLocationFact>> ListLocationTraitsAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Las ubicaciones con una placa no cerrada, también vacía: un destino así no está libre (§6.6). El saldo del
    /// plano sólo cuenta las placas con existencias.</summary>
    Task<IReadOnlyList<Guid>> ListHandlingUnitLocationsAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    Task<IReadOnlyList<RelocationVariantFact>> ListVariantTraitsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

/// <summary>El recurso y las acciones de auditoría (§9). En su propia clase y no en <c>WmsAuditActions</c> (§3.8).</summary>
public static class RelocationAudit
{
    public const string Resource = "wms.relocation_proposal";
    public const string Created = "wms.relocation.created";
    public const string Approved = "wms.relocation.approved";
    public const string Discarded = "wms.relocation.discarded";
}
