using System.Text.Json.Serialization;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una línea del cuerpo de <c>POST /adjustments</c>. <c>Status</c> es el nombre del enum de saldo y <c>QuantityDelta</c>
/// viaja con signo: positivo sube el saldo, negativo lo baja. <c>Serials</c> (spec serie §6.7) son los textos escaneados, obligatorios en una
/// variante por serie y uno por unidad de <c>|QuantityDelta|</c>.</summary>
public sealed record AdjustmentLineRequest(
    Guid LocationId,
    Guid VariantId,
    string? LotCode,
    DateOnly? ExpirationDate,
    string Status,
    decimal QuantityDelta,
    string? CapturedUom,
    decimal? CapturedQty,
    IReadOnlyList<string>? Serials = null);

/// <summary><c>AutoApprove</c> sólo se respeta si quien propone también puede aprobar: si no, el ajuste queda <c>Proposed</c> sin
/// error (un permiso que falta no es un cuerpo inválido).</summary>
public sealed record ProposeAdjustmentRequest(
    Guid WarehouseId,
    Guid? OwnerId,
    string Reason,
    string? Note,
    DateTimeOffset? OccurredAt,
    IReadOnlyList<AdjustmentLineRequest> Lines,
    bool AutoApprove) : IIdempotentRequest;

/// <summary>Cuerpo de <c>approve</c> y de <c>post</c>. En <c>post</c> la versión además forma la clave de idempotencia del servidor.</summary>
public sealed record AdjustmentVersionRequest(long Version) : IVersionedRequest;

public sealed record RejectAdjustmentRequest(long Version, string Note);

/// <summary><c>Serials</c> (spec serie §7): las series que la línea da de baja o de alta, para que la consola muestre qué se ajustó sin leer
/// los movimientos (antes de contabilizar todavía no hay movimientos). Siempre presente, vacía si la línea no es por serie.
/// <c>Status</c> y <c>QuantityDelta</c> son nulos para quien no tiene <c>wms.stock.read</c> en un ajuste de conteo
/// (<see cref="AdjustmentDto.WithoutCountedQuantities"/>): la pantalla muestra «—», no un cero.</summary>
public sealed record AdjustmentLineDto(
    Guid Id,
    Guid LocationId,
    string LocationCode,
    Guid VariantId,
    string ProductName,
    string VariantCode,
    Guid? LotId,
    string? LotCode,
    string? Status,
    decimal? QuantityDelta,
    string BaseUom,
    string? CapturedUom,
    decimal? CapturedQty,
    IReadOnlyList<string> Serials);

/// <summary><c>ProposedBy</c>, <c>ApprovedBy</c> y <c>RejectedBy</c> son <b>membresías</b> (G-5), como en el ledger; <c>Guid.Empty</c> es
/// el sistema (el rechazo automático de un conteo vencido) y los nombres salen de <see cref="MovementActorNamer"/>, con sus mismos
/// textos. Las filas anteriores a G-5 guardan un id de usuario, que no resuelve y se muestra «Sin nombre».
/// <c>AllowedActions</c> (G-7) cruza lo que el estado deja hacer con <c>wms.adjustment.approve</c> de quien llama (vacía sin
/// él), en camelCase y en el orden de los botones: <c>approve</c>, <c>post</c>, <c>reject</c>. No refleja la separación de funciones de
/// un ajuste de conteo ni su vencimiento: esos se responden al actuar (422).</summary>
public sealed record AdjustmentDto(
    Guid Id,
    string Number,
    Guid WarehouseId,
    string WarehouseCode,
    Guid OwnerId,
    string OwnerName,
    string Reason,
    string Status,
    string? Note,
    DateTimeOffset? OccurredAt,
    IReadOnlyList<AdjustmentLineDto> Lines,
    Guid? BatchId,
    Guid ProposedBy,
    string ProposedByName,
    DateTimeOffset ProposedAt,
    Guid? ApprovedBy,
    string? ApprovedByName,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset? PostedAt,
    DateTimeOffset? RejectedAt,
    Guid? RejectedBy,
    string? RejectedByName,
    string? RejectNote,
    long Version,
    IReadOnlyList<string> AllowedActions)
{
    /// <summary>Lo que ve quien no tiene wms.stock.read: un conteo es a ciegas, y la diferencia más lo contado dan lo esperado.</summary>
    public AdjustmentDto WithoutCountedQuantities() =>
        Reason != nameof(AdjustmentReason.CountVariance)
            ? this
            : this with
            {
                // La nota del rechazo, escrita por el sistema o por una persona, puede decir lo que había.
                RejectNote = null,
                // Una línea por clave sin estado: en el muelle, el estado y el número de líneas dicen el signo de la diferencia.
                Lines =
                [
                    .. Lines.GroupBy(line => (line.LocationId, line.VariantId, line.LotId)).Select(group => group.First() with
                    {
                        Status = null,
                        QuantityDelta = null,
                        CapturedUom = null,
                        CapturedQty = null,
                        Serials = [],
                    }),
                ],
            };
}

/// <summary>
/// Cuántos ajustes hay en cada estado con los filtros de la lista salvo <c>status</c>, para las pestañas (G-9). Las claves del contrato
/// son el nombre del estado tal cual y <c>all</c> en minúscula, así que cada propiedad lleva su <c>JsonPropertyName</c> explícito y la
/// política camelCase de la API no las toca. Siempre vienen las cinco, también en cero; <c>All</c> es la suma de los cuatro estados.
/// </summary>
public sealed record AdjustmentStatusCountsDto(
    [property: JsonPropertyName("Proposed")] int Proposed,
    [property: JsonPropertyName("Approved")] int Approved,
    [property: JsonPropertyName("Posted")] int Posted,
    [property: JsonPropertyName("Rejected")] int Rejected,
    [property: JsonPropertyName("all")] int All)
{
    public static AdjustmentStatusCountsDto From(IReadOnlyDictionary<AdjustmentStatus, int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        var proposed = counts.GetValueOrDefault(AdjustmentStatus.Proposed);
        var approved = counts.GetValueOrDefault(AdjustmentStatus.Approved);
        var posted = counts.GetValueOrDefault(AdjustmentStatus.Posted);
        var rejected = counts.GetValueOrDefault(AdjustmentStatus.Rejected);
        return new(proposed, approved, posted, rejected, proposed + approved + posted + rejected);
    }
}

/// <summary><c>Counts</c> lo calcula el servidor: la pantalla nunca suma páginas (G-9).</summary>
public sealed record AdjustmentPageDto(
    IReadOnlyList<AdjustmentDto> Items, int Page, int PageSize, int TotalCount, AdjustmentStatusCountsDto Counts);

/// <summary>Lo que <see cref="AdjustmentDtoComposer"/> lee para nombrar lo que trae un ajuste.</summary>
public sealed record AdjustmentDtoContext(
    IReadOnlyDictionary<Guid, WmsVariantSnapshot> Variants,
    IReadOnlyDictionary<Guid, Lot> Lots,
    IReadOnlyDictionary<Guid, string> BaseUoms,
    MovementActorNames Actors,
    IReadOnlyDictionary<OwnerId, string> OwnerNames);

/// <summary>Arma los DTO de ajustes: los códigos de bodega y ubicación salen de las bodegas, el producto de Catalog, el código del
/// lote de los lotes (incluidos los que la misma transacción acaba de crear) y la unidad base del perfil logístico de la variante.</summary>
public sealed class AdjustmentDtoComposer(
    IExecutionContext executionContext,
    IWarehouseRepository warehouses,
    IWmsCatalogReader catalog,
    ILotRepository lots,
    IVariantProfileRepository profiles,
    MovementActorNamer actorNamer,
    IOwnerRepository owners)
{
    public async Task<AdjustmentDto> ComposeAsync(Adjustment adjustment, Warehouse? warehouse, CancellationToken cancellationToken) =>
        await ComposeAsync(adjustment, warehouse, await LoadContextAsync(adjustment, cancellationToken), cancellationToken);

    /// <summary>Lo que la ficha toma de otros módulos (Catalog y los nombres), junto con lotes, unidades y dueños. Quien compone con un
    /// candado que otras peticiones esperan lo carga antes de abrir la transacción, porque pide otra conexión. No envejece mientras el
    /// ajuste no cambie de versión: tiene las mismas líneas y las mismas personas.</summary>
    public Task<AdjustmentDtoContext> LoadContextAsync(Adjustment adjustment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        return LoadAsync(adjustment.TenantId, [adjustment], cancellationToken);
    }

    public async Task<AdjustmentDto> ComposeAsync(
        Adjustment adjustment, Warehouse? warehouse, AdjustmentDtoContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        ArgumentNullException.ThrowIfNull(context);

        var knownWarehouse = warehouse
            ?? await warehouses.GetAsync(adjustment.TenantId, adjustment.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(adjustment.WarehouseId.Value);
        return ToDto(adjustment, knownWarehouse, context);
    }

    public async Task<IReadOnlyList<AdjustmentDto>> ComposeManyAsync(
        Guid tenantId, IReadOnlyList<Adjustment> adjustments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustments);
        if (adjustments.Count == 0)
        {
            return [];
        }

        var byId = (await warehouses.ListAsync(tenantId, includeInactive: true, cancellationToken)).ToDictionary(warehouse => warehouse.Id);
        var context = await LoadAsync(tenantId, adjustments, cancellationToken);
        return adjustments.Select(adjustment => ToDto(
            adjustment,
            byId.GetValueOrDefault(adjustment.WarehouseId) ?? throw WmsNotFound.Warehouse(adjustment.WarehouseId.Value),
            context)).ToList();
    }

    private async Task<AdjustmentDtoContext> LoadAsync(Guid tenantId, IReadOnlyList<Adjustment> adjustments, CancellationToken cancellationToken)
    {
        var lines = adjustments.SelectMany(adjustment => adjustment.Lines).ToList();
        var variantIds = lines.Select(line => line.VariantId).Distinct().ToList();
        var lotIds = lines.Where(line => line.LotId is not null).Select(line => line.LotId!.Value.Value).Distinct().ToList();
        var variants = (await catalog.GetVariantsAsync(tenantId, variantIds, cancellationToken)).ToDictionary(snapshot => snapshot.VariantId);
        var lotsById = await lots.GetManyAsync(tenantId, lotIds, cancellationToken);
        // Una sola lectura de perfiles por página. Una variante sin perfil guardado muestra la unidad por defecto, igual que el
        // historial de movimientos.
        var baseUoms = (await profiles.ListAsync(tenantId, variantIds, cancellationToken))
            .ToDictionary(profile => profile.VariantId, profile => profile.BaseUom.Value);
        // Una lectura del directorio y una de dueños por página (G-5).
        var actors = await actorNamer.LoadAsync(
            tenantId,
            adjustments.SelectMany(adjustment => new[] { adjustment.ProposedBy, adjustment.ApprovedBy ?? Guid.Empty, adjustment.RejectedBy ?? Guid.Empty }),
            cancellationToken);
        var ownerNames = (await owners.ListAsync(tenantId, cancellationToken)).ToDictionary(owner => owner.Id, owner => owner.Name);
        return new AdjustmentDtoContext(variants, lotsById, baseUoms, actors, ownerNames);
    }

    // G-7: lo que el estado permite, cruzado con el permiso de aprobar (aprobar, contabilizar y rechazar lo exigen las tres).
    private IReadOnlyList<string> AllowedActionsOf(Adjustment adjustment) =>
        executionContext.HasPermission(WmsPermissions.AdjustmentApprove) ? WmsActionNames.Of(adjustment.AllowedActions()) : [];

    // El permiso se lee aquí, como AllowedActionsOf: toda respuesta con un ajuste pasa por este compositor.
    private AdjustmentDto ToDto(Adjustment adjustment, Warehouse warehouse, AdjustmentDtoContext context)
    {
        var dto = ToCompleteDto(adjustment, warehouse, context);
        return executionContext.HasPermission(WmsPermissions.StockRead) ? dto : dto.WithoutCountedQuantities();
    }

    private AdjustmentDto ToCompleteDto(Adjustment adjustment, Warehouse warehouse, AdjustmentDtoContext context) =>
        new(
            adjustment.Id,
            adjustment.Number,
            adjustment.WarehouseId.Value,
            warehouse.Code,
            adjustment.OwnerId.Value,
            context.OwnerNames.GetValueOrDefault(adjustment.OwnerId) ?? string.Empty,
            adjustment.Reason.ToString(),
            adjustment.Status.ToString(),
            adjustment.Note,
            adjustment.OccurredAt,
            adjustment.Lines.OrderBy(line => line.Position).Select(line => ToLineDto(line, warehouse, context)).ToList(),
            adjustment.BatchId,
            adjustment.ProposedBy,
            context.Actors.NameOf(adjustment.ProposedBy),
            adjustment.ProposedAt,
            adjustment.ApprovedBy,
            adjustment.ApprovedBy is { } approver ? context.Actors.NameOf(approver) : null,
            adjustment.ApprovedAt,
            adjustment.PostedAt,
            adjustment.RejectedAt,
            adjustment.RejectedBy,
            adjustment.RejectedBy is { } rejecter ? context.Actors.NameOf(rejecter) : null,
            adjustment.RejectNote,
            adjustment.Version,
            AllowedActionsOf(adjustment));

    private static AdjustmentLineDto ToLineDto(AdjustmentLine line, Warehouse warehouse, AdjustmentDtoContext context)
    {
        var variant = context.Variants.GetValueOrDefault(line.VariantId);
        var lot = line.LotId is { } lotId ? context.Lots.GetValueOrDefault(lotId.Value) : null;
        return new AdjustmentLineDto(
            line.Id,
            line.LocationId.Value,
            warehouse.FindLocation(line.LocationId)?.Code ?? string.Empty,
            line.VariantId,
            variant?.ProductName ?? string.Empty,
            variant?.Code ?? string.Empty,
            line.LotId?.Value,
            lot?.Code,
            line.Status.ToString(),
            line.QuantityDelta,
            context.BaseUoms.GetValueOrDefault(line.VariantId) ?? WmsDefaults.BaseUom,
            line.CapturedUom,
            line.CapturedQty,
            line.Serials);
    }
}
