using BuildingBlocks.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que el diagnóstico encontró y los modos de lote que los equipos del perfil permiten usar.</summary>
public sealed record DiagnosisOutcome(IReadOnlyList<DiagnosisFinding> Findings, IReadOnlyList<string> UsableModes);

/// <summary>
/// Junta lo que <see cref="DiagnosisRules"/> mira (árbol, plano, equipos, membresías activas e historial de 90 días) y lo evalúa (spec
/// 2026-12-07 §5). Sólo lee: ningún <c>Add</c>, ningún guardado, ninguna siembra. Usa la bodega que le pasan, con su árbol cargado.
/// </summary>
public sealed class OperatingProfileDiagnostician(
    IWarehouseLayoutReadStore layouts,
    IEquipmentRepository equipment,
    IWmsMemberDirectory members,
    IWarehouseIntelligenceReader history,
    IClock clock)
{
    public async Task<DiagnosisOutcome> DiagnoseAsync(
        Guid tenantId, Warehouse warehouse, OperatingProfileSettings profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(profile);

        var warehouseId = warehouse.Id.Value;
        var layout = await layouts.GetLayoutAsync(tenantId, warehouseId, cancellationToken);
        var index = LayoutRouteIndex.Build([.. warehouse.Locations.Select(RouteLocationFact.From)], layout);
        var items = await equipment.ListAsync(tenantId, warehouseId, cancellationToken);
        var memberIds = profile.Operators.Select(item => item.MemberId).Distinct().ToList();
        IReadOnlySet<Guid> active = memberIds.Count == 0
            ? new HashSet<Guid>()
            : await members.FindActiveAsync(tenantId, memberIds, cancellationToken);
        var now = clock.UtcNow;
        var sample = await history.ReadDiagnosisHistoryAsync(
            tenantId, warehouseId, now.AddDays(-OperatingProfileFactsCalculator.WindowDays), now, cancellationToken);

        return new DiagnosisOutcome(
            DiagnosisRules.Evaluate(new DiagnosisInput(profile, index, items, active, sample)),
            DiagnosisRules.UsableModes(profile, items));
    }

    /// <summary>La compuerta de activar (spec §3.3 y §2.4 de la simulación), la misma para guardar activando y para activar una versión:
    /// primero el diagnóstico (con algún hallazgo <c>Blocking</c> lanza con la lista entera) y después la estrategia, que tiene que existir
    /// y haberse simulado sobre este mismo perfil (<paramref name="profileFingerprint"/> es la huella guardada con él). Quien la llama
    /// todavía no ha escrito nada.</summary>
    public async Task EnsureActivatableAsync(
        Guid tenantId,
        Warehouse warehouse,
        OperatingProfileSettings profile,
        string? profileFingerprint,
        CancellationToken cancellationToken)
    {
        var findings = (await DiagnoseAsync(tenantId, warehouse, profile, cancellationToken)).Findings;
        if (DiagnosisRules.IsBlocking(findings))
        {
            throw new OperatingProfileBlockedException(findings);
        }

        if (profile.Strategy is not { } strategy)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileStrategyRequired, "Elige una estrategia en la simulación antes de activar el perfil.");
        }

        if (!string.Equals(strategy.Fingerprint, profileFingerprint, StringComparison.Ordinal))
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileStrategyStale,
                "La estrategia elegida es de otra versión del perfil: vuelve a simular y elígela de nuevo.");
        }
    }
}
