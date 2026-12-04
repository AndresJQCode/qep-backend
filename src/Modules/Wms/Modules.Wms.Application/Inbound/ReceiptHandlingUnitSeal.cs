using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// T3b §5.1 y §5.6: sella las placas de una recepción que se confirma o se descarta. Cada placa que se armaba queda <c>Active</c> si tiene
/// saldo y <c>Closed</c> si está vacía; las demás no se tocan. El saldo se lee en la transacción de quien llama, así que ve lo que el ledger
/// acaba de escribir al confirmar y lo que entró antes por un conteo tardío aceptado con la recepción todavía contando. Las que el ledger puso
/// en el lote ya están bloqueadas; una vacía no estuvo en el lote y su fila se escribe al guardar: el candado del documento serializa a quien
/// pueda tocarla (confirmar, descartar, resolver una novedad).
/// </summary>
public static class ReceiptHandlingUnitSeal
{
    /// <returns>Todas las placas de la recepción, ya selladas, en el orden en que se abrieron.</returns>
    public static async Task<IReadOnlyList<ReceiptHandlingUnitDto>> SealAsync(
        IHandlingUnitRepository units, Guid tenantId, Guid receiptId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(units);
        var listed = await ReceiptComposer.ListHandlingUnitsAsync(units, tenantId, receiptId, cancellationToken);
        var building = listed.Where(unit => unit.Status == HandlingUnitStatus.Building).Select(unit => unit.Id).ToList();
        if (building.Count == 0)
        {
            return [.. listed.Select(ReceiptComposer.ToDto)];
        }

        var withStock = (await units.ListContentsAsync(tenantId, building, cancellationToken))
            .Select(content => content.HandlingUnitId)
            .ToHashSet();
        var sealedUnits = new Dictionary<Guid, HandlingUnit>();
        foreach (var unitId in building)
        {
            var unit = await units.GetAsync(tenantId, unitId, cancellationToken)
                ?? throw new InvalidOperationException($"The receipt handling unit {unitId} vanished while sealing the receipt.");
            unit.SealAfterReceipt(withStock.Contains(unitId), now);
            sealedUnits[unitId] = unit;
        }

        return [.. listed.Select(unit => ReceiptComposer.ToDto(sealedUnits.GetValueOrDefault(unit.Id) ?? unit))];
    }
}
