namespace Modules.Pos.Domain;

/// <summary>
/// Caja o turno de un cajero (spec 2026-10-07, «CashSession»). Los acumulados se mueven en la
/// misma transacción que cada venta y la venta mueve la Version: si un cierre y una venta se
/// cruzan, el que commitea segundo choca por concurrencia (412) en vez de dejar una venta fuera
/// del arqueo.
/// </summary>
public sealed class CashSession
{
    // EF Core materializa por aquí; el código sólo crea cajas con Open.
    private CashSession()
    {
        CashierName = string.Empty;
        CompanyName = string.Empty;
        CompanyTaxId = string.Empty;
        CompanyDocumentType = string.Empty;
    }

    public CashSessionId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Quien abrió. Sólo él vende y cierra en esta caja.</summary>
    public MemberId CashierId { get; private set; }

    public string CashierName { get; private set; }

    public Guid CompanyId { get; private set; }

    public string CompanyName { get; private set; }

    public string CompanyTaxId { get; private set; }

    public string CompanyDocumentType { get; private set; }

    public string? CompanyAddress { get; private set; }

    public string? CompanyPhone { get; private set; }

    /// <summary>
    /// Si la empresa cobraba IVA al abrir (spec 2026-11-17 R4). La tasa efectiva de cada línea es
    /// <c>CompanyChargesVat ? tasa del producto : 0</c>, en la vista previa y en la venta. Una caja abierta
    /// antes de la columna la tiene en <c>true</c>: así vendía.
    /// </summary>
    public bool CompanyChargesVat { get; private set; } = true;

    /// <summary>
    /// País (ISO alfa-2, mayúsculas) de la empresa al abrir, congelado (spec 2026-12-12): decide el consumidor final de
    /// las ventas sin cliente. Null en una caja abierta antes de la columna, que vende con la regla de Colombia.
    /// </summary>
    public string? CompanyCountry { get; private set; }

    /// <summary>La tasa con que esta caja cobra un producto de <paramref name="productTaxPercentage"/>.</summary>
    public int EffectiveTaxPercentage(int productTaxPercentage) => CompanyChargesVat ? productTaxPercentage : 0;

    /// <summary>
    /// La moneda por defecto del tenant al abrir, congelada: si el tenant la cambia con la caja
    /// abierta, esta caja sigue vendiendo en la suya y sólo la siguiente toma la nueva.
    /// </summary>
    public string Currency { get; private set; } = "COP";

    public CashSessionStatus Status { get; private set; }

    public decimal OpeningFloat { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public int SalesCount { get; private set; }

    public int VoidedCount { get; private set; }

    public decimal SalesTotal { get; private set; }

    /// <summary>Efectivo neto: lo aplicado de cada venta (recibido − cambio), no el billete.</summary>
    public decimal CashTotal { get; private set; }

    public decimal CardTotal { get; private set; }

    public decimal TransferTotal { get; private set; }

    /// <summary>
    /// La propina cobrada, por medio (spec 911). Va aparte de <see cref="SalesTotal"/> y de los totales por medio, que son sólo
    /// venta; la de efectivo sí es plata que está en la caja.
    /// </summary>
    public decimal CashTipTotal { get; private set; }

    public decimal CardTipTotal { get; private set; }

    public decimal TransferTipTotal { get; private set; }

    public decimal? ExpectedCash { get; private set; }

    public decimal? CountedCash { get; private set; }

    public decimal? CashDifference { get; private set; }

    public string? ClosingNote { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>
    /// Lo anulado después del cierre, aparte del arqueo: los acumulados de arriba quedan como se
    /// firmaron y esto dice cuánto de ellos se deshizo después. Una caja abierta los tiene en cero.
    /// </summary>
    public int VoidedAfterCloseCount { get; private set; }

    public decimal VoidedAfterCloseTotal { get; private set; }

    /// <summary>Efectivo aplicado (recibido − cambio), igual que <see cref="CashTotal"/>.</summary>
    public decimal VoidedAfterCloseCashTotal { get; private set; }

    public decimal VoidedAfterCloseCardTotal { get; private set; }

    public decimal VoidedAfterCloseTransferTotal { get; private set; }

    /// <summary>La propina de lo anulado después del cierre, por medio: explica la plata que se devolvió (spec 911).</summary>
    public decimal VoidedAfterCloseCashTipTotal { get; private set; }

    public decimal VoidedAfterCloseCardTipTotal { get; private set; }

    public decimal VoidedAfterCloseTransferTipTotal { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>El esperado mientras la caja sigue abierta: base + efectivo neto + propina en efectivo.</summary>
    public decimal LiveExpectedCash => OpeningFloat + CashTotal + CashTipTotal;

    public static CashSession Open(
        CashSessionId id,
        Guid tenantId,
        MemberId cashier,
        string cashierName,
        PosCompanySnapshot company,
        string currency,
        decimal openingFloat,
        DateTimeOffset at)
    {
        if (openingFloat < 0 || openingFloat > PosLimits.MaxCashAmount || !PosLimits.HasValidScale(openingFloat))
        {
            throw new PosDomainException(
                "pos.session.opening_float_invalid",
                "The opening float must be between 0 and 100000000 with at most 2 decimals.");
        }

        return new CashSession
        {
            Id = id,
            TenantId = tenantId,
            CashierId = cashier,
            CashierName = cashierName,
            CompanyId = company.CompanyId,
            CompanyName = company.Name,
            CompanyTaxId = company.TaxId,
            CompanyDocumentType = company.DocumentType,
            CompanyAddress = company.Address,
            CompanyPhone = company.Phone,
            CompanyChargesVat = company.ChargesVat,
            CompanyCountry = string.IsNullOrWhiteSpace(company.Country) ? null : company.Country.Trim().ToUpperInvariant(),
            // Already a catalogue code: OpenCashSessionHandler runs Currencies.Normalize.
            Currency = currency,
            Status = CashSessionStatus.Open,
            OpeningFloat = openingFloat,
            OpenedAt = at,
            // Nace en 1, como Company: el If-Match del cierre manda esta versión.
            Version = 1,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    /// <summary>
    /// Congela el arqueo. La versión esperada la compara el handler, no el dominio (mismo reparto
    /// que UpdateOrdersExportLayout).
    /// </summary>
    public void Close(decimal countedCash, string? note, DateTimeOffset at)
    {
        EnsureOpen("pos.session.not_open", "The cash session is not open.");

        if (countedCash < 0 || countedCash > PosLimits.MaxCountedCash || !PosLimits.HasValidScale(countedCash))
        {
            throw new PosDomainException(
                "pos.session.counted_cash_invalid",
                "The counted cash must be between 0 and 1000000000 with at most 2 decimals.");
        }

        var expected = LiveExpectedCash;
        ExpectedCash = expected;
        CountedCash = countedCash;
        CashDifference = countedCash - expected;
        ClosingNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        Status = CashSessionStatus.Closed;
        ClosedAt = at;
        Touch(at);
    }

    /// <summary>Suma la venta a los acumulados. Exige la caja abierta.</summary>
    public void RegisterSale(PosSale sale, DateTimeOffset at)
    {
        EnsureOpen("pos.session.not_open", "The cash session is not open.");
        EnsureOwns(sale);

        // Una venta anulada ya no entra al arqueo. No se detecta el doble registro de una venta
        // completada: la venta no guarda si ya fue contada, y el handler la registra una sola vez.
        if (sale.Status != PosSaleStatus.Completed)
        {
            throw new InvalidOperationException($"Sale '{sale.Id}' is not completed and cannot be registered.");
        }

        Accumulate(sale, +1);
        SalesCount++;
        Touch(at);
    }

    /// <summary>
    /// Con la caja abierta resta exactamente lo que sumó RegisterSale. Una caja cerrada es un arqueo
    /// que alguien ya firmó y queda como está (spec 2026-12-08): la venta se suma aparte, a lo
    /// anulado después del cierre. En los dos casos mueve la Version, que es lo que serializa dos
    /// anulaciones a la vez y evita perder una suma.
    /// </summary>
    public void RegisterVoid(PosSale sale, DateTimeOffset at)
    {
        EnsureOwns(sale);

        // Restar una venta que sigue completada dejaría el arqueo bajo lo que de verdad entró.
        if (sale.Status != PosSaleStatus.Voided)
        {
            throw new InvalidOperationException($"Sale '{sale.Id}' is not voided and cannot be unregistered.");
        }

        if (Status == CashSessionStatus.Open)
        {
            Accumulate(sale, -1);
            SalesCount--;
            VoidedCount++;
        }
        else
        {
            AddVoidedAfterClose(sale);
        }

        Touch(at);
    }

    private void EnsureOwns(PosSale sale)
    {
        if (sale.CashSessionId != Id)
        {
            throw new InvalidOperationException($"Sale '{sale.Id}' does not belong to cash session '{Id}'.");
        }
    }

    private void Accumulate(PosSale sale, int sign)
    {
        var (cash, card, transfer) = AmountsByMethod(sale, payment => payment.Amount);
        SalesTotal += sign * sale.Total;
        CashTotal += sign * cash;
        CardTotal += sign * card;
        TransferTotal += sign * transfer;

        var tips = AmountsByMethod(sale, payment => payment.TipAmount);
        CashTipTotal += sign * tips.Cash;
        CardTipTotal += sign * tips.Card;
        TransferTipTotal += sign * tips.Transfer;
    }

    private void AddVoidedAfterClose(PosSale sale)
    {
        var (cash, card, transfer) = AmountsByMethod(sale, payment => payment.Amount);
        VoidedAfterCloseCount++;
        VoidedAfterCloseTotal += sale.Total;
        VoidedAfterCloseCashTotal += cash;
        VoidedAfterCloseCardTotal += card;
        VoidedAfterCloseTransferTotal += transfer;

        var tips = AmountsByMethod(sale, payment => payment.TipAmount);
        VoidedAfterCloseCashTipTotal += tips.Cash;
        VoidedAfterCloseCardTipTotal += tips.Card;
        VoidedAfterCloseTransferTipTotal += tips.Transfer;
    }

    // Por medio: en Cash, Amount es lo aplicado a la venta (recibido menos cambio y menos propina), no el billete.
    private static (decimal Cash, decimal Card, decimal Transfer) AmountsByMethod(
        PosSale sale, Func<PosPayment, decimal> amount)
    {
        decimal cash = 0, card = 0, transfer = 0;
        foreach (var payment in sale.Payments)
        {
            switch (payment.Method)
            {
                case PosPaymentMethod.Cash:
                    cash += amount(payment);
                    break;
                case PosPaymentMethod.Card:
                    card += amount(payment);
                    break;
                case PosPaymentMethod.Transfer:
                    transfer += amount(payment);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown payment method '{payment.Method}'.");
            }
        }

        return (cash, card, transfer);
    }

    private void EnsureOpen(string code, string message)
    {
        if (Status != CashSessionStatus.Open)
        {
            throw new PosDomainException(code, message);
        }
    }

    private void Touch(DateTimeOffset at)
    {
        Version++;
        UpdatedAt = at;
    }
}
