namespace Modules.Wms.Domain.Inventory;

/// <summary>Las reglas de un movimiento que dependen del perfil de la variante y del estado de las ubicaciones.</summary>
public static class LedgerEntryRules
{
    public const int MaxPastDays = 30;
    public const int MaxFutureMinutes = 5;

    /// <summary>La holgura de reloj de un celular, la misma del futuro: un escaneo real puede traer la hora atrasada hasta tanto.
    /// </summary>
    public const int ClockToleranceMinutes = MaxFutureMinutes;

    /// <summary>La misma ventana como pregunta: lo que se fechó fuera de ella ya no se puede contabilizar.</summary>
    public static bool IsOccurredAtInWindow(DateTimeOffset occurredAt, DateTimeOffset now) =>
        occurredAt >= now.AddDays(-MaxPastDays) && occurredAt <= now.AddMinutes(MaxFutureMinutes);

    /// <summary>S12: la fecha física no puede ser de hace más de 30 días ni estar más de 5 minutos en el futuro.</summary>
    public static void EnsureOccurredAtInWindow(DateTimeOffset occurredAt, DateTimeOffset now)
    {
        if (!IsOccurredAtInWindow(occurredAt, now))
        {
            throw new WmsDomainException(
                WmsErrorCodes.MovementOccurredAtOutOfRange,
                "La fecha del movimiento tiene que estar entre hace 30 días y dentro de 5 minutos.");
        }
    }

    public static void Validate(
        LedgerEntry entry,
        LedgerVariantRules variant,
        LedgerLocationInfo from,
        LedgerLocationInfo to,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (from.Id != entry.From.LocationId || to.Id != entry.To.LocationId)
        {
            throw new ArgumentException("The location info does not match the entry keys.", nameof(from));
        }

        EnsureOccurredAtInWindow(entry.OccurredAt, now);

        if (decimal.Round(entry.Quantity, variant.BaseUomPrecision) != entry.Quantity)
        {
            throw new WmsDomainException(
                WmsErrorCodes.UomPrecisionExceeded,
                $"La cantidad admite como máximo {variant.BaseUomPrecision} decimales para esta variante.");
        }

        EnsureTracking(entry, variant);
        // Una compensación conserva la captura del original sólo para trazarla: la cantidad base ya está en el movimiento y el perfil
        // pudo cambiar después, así que revalidarla dejaría el reverso imposible para siempre.
        if (entry.ReversesMovementId is null)
        {
            EnsureCapture(entry, variant);
        }

        if (from.IsBlocked || to.IsBlocked)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationBlocked, "Una de las ubicaciones está bloqueada.");
        }

        // Una ubicación en conteo sólo admite lo que el propio conteo escribe: el ajuste y su compensación (S20).
        if ((from.IsCounting || to.IsCounting) && entry.Reason is not (MovementReason.Adjustment or MovementReason.Reversal))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationCounting, "Una de las ubicaciones está en conteo.");
        }
    }

    /// <summary>Un cambio de lo apartado pasa por las mismas reglas de seguimiento que un movimiento: el lote que exige o prohíbe el perfil. Soltar
    /// (cantidad negativa) siempre se permite aunque la ubicación se haya bloqueado después; apartar no.</summary>
    public static void ValidateShift(ReservationShift shift, LedgerVariantRules variant, LedgerLocationInfo location)
    {
        ArgumentNullException.ThrowIfNull(shift);
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(location);

        switch (variant.Tracking)
        {
            case TrackingPolicy.Lot when shift.Key.LotId is null:
                throw new WmsDomainException(WmsErrorCodes.LotRequired, "La variante se controla por lote: lo apartado necesita lote.");
            // Spec serie §5.1 y §6.3: la variante por serie se aparta por cantidad sobre la clave, como una sin lote; la serie se elige al tomar.
            case TrackingPolicy.None or TrackingPolicy.Serial when shift.Key.LotId is not null:
                throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "La variante no se controla por lote: lo apartado no puede traer lote.");
            default:
                break;
        }

        if (shift.Quantity > 0m)
        {
            if (location.IsBlocked)
            {
                throw new WmsDomainException(WmsErrorCodes.LocationBlocked, "La ubicación está bloqueada.");
            }

            if (location.IsCounting)
            {
                throw new WmsDomainException(WmsErrorCodes.LocationCounting, "La ubicación está en conteo.");
            }
        }
    }

    private static void EnsureTracking(LedgerEntry entry, LedgerVariantRules variant)
    {
        if (variant.Tracking != TrackingPolicy.Serial && entry.SerialUnitIds.Count > 0)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialNotAllowed, "Este producto no se controla por serie: no escanees series.");
        }

        switch (variant.Tracking)
        {
            case TrackingPolicy.Lot when entry.From.LotId is null:
                throw new WmsDomainException(WmsErrorCodes.LotRequired, "La variante se controla por lote: el movimiento necesita lote.");
            case TrackingPolicy.None or TrackingPolicy.Serial when entry.From.LotId is not null:
                throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "La variante no se controla por lote: el movimiento no puede traer lote.");
            case TrackingPolicy.Serial:
                EnsureSerials(entry);
                break;
            default:
                break;
        }
    }

    // Spec serie §5.1 y §5.4: una serie por unidad, sin repetidas. Sin series sólo desde una placa: el ledger le asigna todas las de la placa
    // (y responde wms.serial.required si la entrada no la saca entera). Lo suelto nunca se expande: quien mueve una parte escanea.
    private static void EnsureSerials(LedgerEntry entry)
    {
        if (entry.SerialUnitIds.Count == 0)
        {
            if (entry.From.HandlingUnitId is null)
            {
                throw new WmsDomainException(WmsErrorCodes.SerialRequired, "Este producto se controla por serie: escanea la serie.");
            }

            if (decimal.Truncate(entry.Quantity) != entry.Quantity)
            {
                throw new WmsDomainException(WmsErrorCodes.SerialCountMismatch, "Una serie es una unidad entera: la cantidad no puede tener decimales.");
            }

            return;
        }

        if (entry.SerialUnitIds.Count != entry.Quantity)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialCountMismatch, "El número de series no coincide con la cantidad.");
        }

        if (entry.SerialUnitIds.Distinct().Count() != entry.SerialUnitIds.Count)
        {
            throw new WmsDomainException(WmsErrorCodes.SerialDuplicate, "Escaneaste la misma serie dos veces.");
        }
    }

    private static void EnsureCapture(LedgerEntry entry, LedgerVariantRules variant)
    {
        var captured = entry.Captured;
        if (captured is null)
        {
            return;
        }

        decimal expected;
        if (string.Equals(captured.Uom, variant.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            expected = 1m;
        }
        else if (!TryFactor(variant.ConversionFactors, captured.Uom, out expected))
        {
            throw new WmsDomainException(WmsErrorCodes.UomFactorMismatch, "La presentación capturada no existe en el perfil de la variante.");
        }

        if (captured.Factor != expected || captured.Quantity * captured.Factor != entry.Quantity)
        {
            throw new WmsDomainException(WmsErrorCodes.UomFactorMismatch, "El factor o la cantidad capturados no coinciden con el perfil de la variante.");
        }
    }

    // Aunque el diccionario venga sin comparador insensible, la captura se compara sin distinguir mayúsculas.
    private static bool TryFactor(IReadOnlyDictionary<string, decimal> factors, string uom, out decimal factor)
    {
        if (factors.TryGetValue(uom, out factor))
        {
            return true;
        }

        foreach (var (code, value) in factors)
        {
            if (string.Equals(code, uom, StringComparison.OrdinalIgnoreCase))
            {
                factor = value;
                return true;
            }
        }

        factor = 0m;
        return false;
    }
}
