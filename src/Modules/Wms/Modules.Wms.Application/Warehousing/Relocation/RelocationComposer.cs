using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Arma la respuesta de una propuesta (spec 2026-12-07 §4.2) para calcular, leer, aprobar y descartar: los nombres de Catalog y los
/// códigos de las ubicaciones se resuelven en una consulta por conjunto. Una variante que Catalog ya no conoce sale con los nombres
/// en <c>null</c> y una ubicación borrada, con el código vacío: la propuesta es historia y se sigue pudiendo leer.
/// </summary>
public sealed class RelocationComposer(IWarehouseLayoutReadStore layouts, IWmsCatalogReader catalog)
{
    /// <summary><paramref name="status"/> es el que se muestra: el <c>GET</c> manda el efectivo (§6.10) y las escrituras, el
    /// guardado.</summary>
    public async Task<RelocationProposalDto> ComposeAsync(
        RelocationProposal proposal, RelocationProposalStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposal);

        var codes = (await layouts.ListLocationsAsync(proposal.TenantId, proposal.WarehouseId, cancellationToken))
            .ToDictionary(location => location.Id, location => location.Code);
        var variants = (await catalog.GetVariantsAsync(
            proposal.TenantId, [.. proposal.Moves.Select(move => move.VariantId).Distinct()], cancellationToken))
            .ToDictionary(snapshot => snapshot.VariantId);

        return new RelocationProposalDto(
            proposal.Id,
            status.ToString(),
            proposal.Origin.ToString(),
            new RelocationParamsDto(proposal.Objective.ToString(), proposal.Scope.ToString(), proposal.MaxMoves),
            new RelocationRulesDto(proposal.Rules.ComfortLevelsOnly, proposal.Rules.SameAisleOnly),
            [.. proposal.Moves.OrderBy(move => move.Ordinal).Select(move =>
            {
                var variant = variants.GetValueOrDefault(move.VariantId);
                return new RelocationMoveDto(
                    move.HandlingUnitId,
                    // DV-1: hoy no hay placas en almacenamiento, así que no hay código que resolver.
                    HandlingUnitCode: null,
                    variant?.VariantName,
                    move.FromLocationId,
                    move.ToLocationId,
                    move.Valid,
                    move.Rejection,
                    move.SavedMetersPerDay,
                    move.VariantId,
                    variant?.ProductName,
                    codes.GetValueOrDefault(move.FromLocationId, string.Empty),
                    codes.GetValueOrDefault(move.ToLocationId, string.Empty),
                    move.Units,
                    move.AbcClass,
                    move.TaskId);
            })],
            proposal.ValidCount,
            ToDto(proposal.Before),
            ToDto(proposal.After),
            proposal.BasedOnProfileVersion,
            proposal.ExpiresAt,
            proposal.CreatedAt,
            proposal.ResolvedAt,
            proposal.WindowDays,
            proposal.TravelOrigin,
            proposal.AiExplanation,
            proposal.AiRequestId);
    }

    private static RelocationMetricsDto ToDto(RelocationMetrics metrics) =>
        new(metrics.MetersPerLine, metrics.HoursPerDay, metrics.ClassAInGoldenZonePct);
}
