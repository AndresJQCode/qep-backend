namespace Modules.Wms.Domain.Inventory;

/// <summary>Las reglas de una entrada que lleva una asignación (<see cref="LedgerEntry.CarriesReservation"/>): la asignación tiene que
/// estar abierta, ser de esa clave de saldo y cubrir la cantidad. Quien la incumple es un llamador defectuoso, no un dato de usuario:
/// por eso lanza <see cref="InvalidOperationException"/> y no un código de negocio.</summary>
public static class LedgerReservationRules
{
    public static void EnsureCanCarry(LedgerEntry entry, Reservation reservation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(reservation);

        if (entry.CarriesReservation != reservation.Id)
        {
            throw new ArgumentException("The reservation is not the one the entry carries.", nameof(reservation));
        }

        // El estado es dato del movimiento, no de la reserva: una asignación sólo viaja de Available a Available.
        if (entry.From.Status != StockStatus.Available || entry.To.Status != StockStatus.Available)
        {
            throw new WmsDomainException(WmsErrorCodes.StockStatusInvalid, "Una asignación sólo viaja entre saldos en estado Available.");
        }

        if (reservation.Status != ReservationStatus.Open)
        {
            throw new InvalidOperationException($"Reservation '{reservation.Id}' is {reservation.Status}: only an open one can travel.");
        }

        if (reservation.LocationId != entry.From.LocationId
            || reservation.OwnerId != entry.From.OwnerId
            || reservation.VariantId != entry.From.VariantId
            || reservation.LotId?.Value != entry.From.LotId
            || reservation.HandlingUnitId != entry.From.HandlingUnitId)
        {
            throw new InvalidOperationException(
                $"Reservation '{reservation.Id}' is not allocated on the origin balance of the movement.");
        }

        if (reservation.Quantity < entry.Quantity)
        {
            throw new InvalidOperationException(
                $"Reservation '{reservation.Id}' covers {reservation.Quantity}, less than the {entry.Quantity} the movement carries.");
        }
    }
}
