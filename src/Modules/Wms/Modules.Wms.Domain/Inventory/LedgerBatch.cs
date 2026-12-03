namespace Modules.Wms.Domain.Inventory;

/// <summary>Un lote de movimientos que se aplican juntos o ninguno, bajo una sola llave de idempotencia. Tope de 500 (RNF-07).</summary>
public sealed class LedgerBatch
{
    public const int MaxEntries = 500;

    public LedgerBatch(
        Guid tenantId,
        Guid batchId,
        string idempotencyKey,
        LedgerActor actor,
        IReadOnlyList<LedgerEntry> entries,
        IReadOnlyList<ReservationShift>? reservationShifts = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(entries);
        reservationShifts ??= [];
        if (entries.Count == 0 && reservationShifts.Count == 0)
        {
            throw new ArgumentException("A ledger batch needs at least one entry or one reservation shift.", nameof(entries));
        }

        if (entries.Count > MaxEntries || reservationShifts.Count > MaxEntries)
        {
            throw new WmsDomainException(WmsErrorCodes.BatchTooLarge, $"Un lote admite como máximo {MaxEntries} movimientos.");
        }

        // Una asignación viaja una sola vez por lote: dos entradas con la misma moverían más de lo que cubre.
        var carried = entries.Where(entry => entry.CarriesReservation is not null).Select(entry => entry.CarriesReservation).ToArray();
        if (carried.Length != carried.Distinct().Count())
        {
            throw new ArgumentException("A reservation can travel only once per batch.", nameof(entries));
        }

        TenantId = tenantId;
        BatchId = batchId;
        IdempotencyKey = idempotencyKey;
        Actor = actor;
        Entries = entries;
        ReservationShifts = reservationShifts;
    }

    public Guid TenantId { get; }

    public Guid BatchId { get; }

    public string IdempotencyKey { get; }

    public LedgerActor Actor { get; }

    public IReadOnlyList<LedgerEntry> Entries { get; }

    /// <summary>T5 D-11: lo que sólo aparta o libera, sin mover mercancía. Un lote puede traer sólo esto.</summary>
    public IReadOnlyList<ReservationShift> ReservationShifts { get; }
}
