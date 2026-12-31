using System.Globalization;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Una diferencia de un conteo sobre una clave de saldo.</summary>
/// <param name="OnHand">El saldo de los estados que el conteo ve juntos; lo esperado es su suma.</param>
/// <param name="AdjustmentNote">La nota del ajuste.</param>
/// <param name="CountName">Cómo nombra la novedad al conteo: «{CountName}: contó … y el sistema tenía ….»</param>
/// <param name="AuditSource">Lo que la auditoría del ajuste dice de su origen, además de sus campos de siempre.</param>
public sealed record CountVarianceDraft(
    WarehouseId WarehouseId,
    StockKey Key,
    IReadOnlyDictionary<StockStatus, decimal> OnHand,
    bool AtReceivingDock,
    decimal Counted,
    string AdjustmentNote,
    string CountName,
    Guid? SourceTaskId,
    Guid? SourceTaskLineId,
    Guid CountedBy,
    string? DeviceId,
    string? OperationKey,
    DateTimeOffset OccurredAt,
    IReadOnlyDictionary<string, string?> AuditSource);

public sealed record ProposedCountVariance(Adjustment Adjustment, Incident Variance);

/// <summary>
/// Lo que sale de una diferencia de conteo, sea de un <c>Count</c> o de un conteo por RFID: un ajuste <c>CountVariance</c> propuesto
/// (nunca toca el ledger: el movimiento lo hace el ajuste una vez aprobado) y la novedad <c>CountVariance</c> que lo sigue, que es la
/// que da la frescura y la separación de funciones. No guarda: corre en la transacción de quien llama.
/// </summary>
public sealed class CountVarianceProposer(
    IAdjustmentRepository adjustments,
    IIncidentRepository incidents,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext)
{
    /// <summary>Un ajuste y una novedad por cada diferencia, en el orden recibido. Numera primero los ajustes (<c>adj-seq</c>) y
    /// después las novedades (<c>incident-seq</c>); sin diferencias no toma ningún lock.</summary>
    public async Task<IReadOnlyList<ProposedCountVariance>> ProposeAsync(
        Guid tenantId,
        DateOnly numberingDay,
        IReadOnlyList<CountVarianceDraft> drafts,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (drafts.Count == 0)
        {
            return [];
        }

        var adjustmentNumbers = await adjustments.NextNumbersAsync(tenantId, numberingDay, drafts.Count, cancellationToken);
        var incidentNumbers = await incidents.NextNumbersAsync(tenantId, numberingDay, drafts.Count, cancellationToken);
        return [.. drafts.Select((draft, index) => Propose(tenantId, draft, adjustmentNumbers[index], incidentNumbers[index], now))];
    }

    private ProposedCountVariance Propose(
        Guid tenantId, CountVarianceDraft draft, string adjustmentNumber, string incidentNumber, DateTimeOffset now)
    {
        var key = draft.Key;
        var owner = new OwnerId(key.OwnerId);
        var location = new LocationId(key.LocationId);
        LotId? lot = key.LotId is { } lotId ? new LotId(lotId) : null;
        var expected = draft.OnHand.Values.Sum();

        var adjustment = Adjustment.Propose(
            tenantId,
            adjustmentNumber,
            owner,
            draft.WarehouseId,
            AdjustmentReason.CountVariance,
            draft.AdjustmentNote,
            draft.OccurredAt,
            // La diferencia se reparte entre los estados con la regla de BlindCount: el faltante sale primero de la clave contada.
            [
                .. BlindCount.Split(key.Status, draft.AtReceivingDock, draft.OnHand, draft.Counted - expected)
                    .Select(share => AdjustmentLine.Create(location, key.VariantId, lot, share.Status, share.Delta, null, null)),
            ],
            draft.CountedBy,
            now);
        adjustments.Add(adjustment);

        var changedFields = new Dictionary<string, string?>
        {
            ["ownerId"] = key.OwnerId.ToString(),
            ["number"] = adjustment.Number,
            ["reason"] = adjustment.Reason.ToString(),
            ["lineCount"] = adjustment.Lines.Count.ToString(CultureInfo.InvariantCulture),
            ["note"] = adjustment.Note,
        };
        foreach (var (field, value) in draft.AuditSource)
        {
            changedFields[field] = value;
        }

        auditRecorder.Record(
            tenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            AdjustmentProposed,
            Resources.Adjustment,
            adjustment.Id.ToString(),
            changedFields,
            now);

        var variance = Incident.Report(
            tenantId,
            incidentNumber,
            draft.WarehouseId,
            owner,
            IncidentType.CountVariance,
            new IncidentSubject(
                draft.SourceTaskId, draft.SourceTaskLineId, location, key.VariantId, lot, key.Status, expected, draft.Counted),
            $"{draft.CountName}: contó {draft.Counted.ToString("0.######", CultureInfo.InvariantCulture)} y el sistema tenía "
            + expected.ToString("0.######", CultureInfo.InvariantCulture) + ".",
            null,
            null,
            [],
            draft.CountedBy,
            draft.DeviceId,
            draft.OperationKey,
            draft.OccurredAt,
            now);
        variance.AttachAdjustment(adjustment.Id);
        incidents.Add(variance);

        return new ProposedCountVariance(adjustment, variance);
    }
}
