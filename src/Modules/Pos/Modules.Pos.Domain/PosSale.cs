using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Domain;

/// <summary>
/// Venta de mostrador (spec 2026-10-07, «PosSale»). Atómica: sólo existe completada o anulada. Sin
/// Version propia: la anulación la serializa la Version de la caja.
/// </summary>
public sealed class PosSale
{
    /// <summary>422 de una venta sin cliente que pasa el tope de la factura simplificada (spec 2026-12-12).</summary>
    public const string FinalConsumerOverLimitCode = "pos.sale.final_consumer_over_limit";

    private readonly List<PosSaleLine> _lines = [];
    private readonly List<PosPayment> _payments = [];

    // La regla con que se cobró la venta (spec 2026-10-27 §4). Nulas en una venta anterior a la regla: se
    // leen con la de siempre de su moneda. EF las materializa por el campo.
    private int? _priceRoundingDecimals;
    private PriceRoundingMode? _priceRoundingMode;

    private PosSale()
    {
        RequestFingerprint = string.Empty;
        SaleNumber = string.Empty;
        CustomerName = string.Empty;
    }

    public PosSaleId Id { get; private set; }

    /// <summary>SHA-256 del cuerpo canónico: sólo sirve para reconocer una repetición.</summary>
    public string RequestFingerprint { get; private set; }

    public Guid TenantId { get; private set; }

    public CashSessionId CashSessionId { get; private set; }

    public MemberId CashierId { get; private set; }

    /// <summary>Vacío hasta AssignNumber, que corre adentro de la transacción, después de validar todo.</summary>
    public string SaleNumber { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string CustomerName { get; private set; }

    public string? CustomerIdentificationType { get; private set; }

    /// <summary>El número del cliente de la venta, que puede ser nulo si el tenant no exige el documento al facturar
    /// (spec 2026-11-09). El del consumidor final sólo va cuando no hay cliente: un cliente sin documento nunca lo hereda.</summary>
    public string? CustomerIdentificationNumber { get; private set; }

    /// <summary>Copiada de la caja, nunca leída en vivo: una caja no mezcla monedas.</summary>
    public string Currency { get; private set; } = "COP";

    /// <summary>La regla de redondeo con la que se cobró esta venta. Cambiar la del tenant después no la
    /// mueve. Con cualquiera de las dos columnas nula (una venta anterior a la regla) es la de siempre de
    /// su moneda.</summary>
    public PriceRounding PriceRounding =>
        _priceRoundingDecimals is { } decimals && _priceRoundingMode is { } mode
            ? new PriceRounding(decimals, mode)
            : PriceRounding.LegacyFor(Currency);

    public IReadOnlyList<PosSaleLine> Lines => _lines;

    public IReadOnlyList<PosPayment> Payments => _payments;

    public decimal Subtotal { get; private set; }

    public decimal TaxAmount { get; private set; }

    public decimal DiscountAmount { get; private set; }

    public decimal Total { get; private set; }

    public decimal ChangeAmount { get; private set; }

    /// <summary>La propina, en la moneda de la venta (spec 911). No entra en <see cref="Total"/> ni en impuestos; 0 en mostrador.</summary>
    public decimal TipAmount { get; private set; }

    /// <summary>De qué cuenta de mesa salió la venta; nula en mostrador.</summary>
    public TableCheckId? TableCheckId { get; private set; }

    public PosSaleStatus Status { get; private set; }

    public string? VoidReason { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    public MemberId? VoidedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Valida y calcula líneas → encabezado → pagos, y sólo entonces construye: nada se asigna
    /// hasta que todo valida (lección de Company.Update).
    /// </summary>
    public static PosSale Create(
        PosSaleId id,
        string fingerprint,
        CashSession session,
        IReadOnlyList<PosSaleLineInput> lines,
        IReadOnlyList<PosPaymentInput> payments,
        DateTimeOffset at,
        PosSaleCustomer? customer = null,
        PriceRounding? rounding = null,
        decimal tipAmount = 0m,
        TableCheckId? tableCheckId = null)
    {
        Tip.EnsureValid(tipAmount);

        if (lines.Count == 0)
        {
            throw new PosDomainException("pos.sale.lines_required", "A sale needs at least one line.");
        }

        if (lines.Count > PosLimits.MaxLines)
        {
            throw new PosDomainException("pos.sale.too_many_lines", "A sale cannot have more than 200 lines.");
        }

        // Null sólo en pruebas viejas: la de siempre de la moneda de la caja.
        var rule = rounding ?? PriceRounding.LegacyFor(session.Currency);
        var builtLines = lines.Select((line, index) => PosSaleLine.Create(id, index + 1, line, rule, at)).ToList();

        // Idéntico a Quotation.RecalculateTotals sin excedente ni retención.
        var subtotal = VatIncludedLine.Round(builtLines.Sum(line => line.Subtotal));
        var discount = VatIncludedLine.Round(builtLines.Sum(line => line.DiscountAmount));
        var tax = VatIncludedLine.Round(builtLines.Sum(line => line.TaxAmount));
        var total = subtotal + tax;

        EnsureAmountsFit(builtLines.Select(line => line.UnitPrice), subtotal, discount, tax, total);

        // Spec 2026-12-12: sin cliente la venta es al consumidor final de la empresa de la caja (su país, congelado al abrir).
        // El límite sólo corre acá: con un cliente identificado no hay factura simplificada.
        var finalConsumer = FinalConsumers.For(session.CompanyCountry);
        if (customer is null)
        {
            finalConsumer.EnsureWithinLimit(total, session.Currency, FinalConsumerOverLimitCode);
        }

        var (builtPayments, change) = BuildPayments(id, total, tipAmount, payments);

        var sale = new PosSale
        {
            Id = id,
            RequestFingerprint = fingerprint,
            TenantId = session.TenantId,
            CashSessionId = session.Id,
            CashierId = session.CashierId,
            Currency = session.Currency,
            CustomerId = customer?.Id,
            CustomerName = customer?.Name ?? finalConsumer.Name,
            CustomerIdentificationType = customer?.IdentificationType,
            CustomerIdentificationNumber = customer is null ? finalConsumer.IdentificationNumber : customer.IdentificationNumber,
            Subtotal = subtotal,
            DiscountAmount = discount,
            TaxAmount = tax,
            Total = total,
            ChangeAmount = change,
            TipAmount = tipAmount,
            TableCheckId = tableCheckId,
            Status = PosSaleStatus.Completed,
            CreatedAt = at,
        };
        sale._priceRoundingDecimals = rule.Decimals;
        sale._priceRoundingMode = rule.Mode;
        sale._lines.AddRange(builtLines);
        sale._payments.AddRange(builtPayments);
        return sale;
    }

    /// <summary>
    /// Que cada importe que se guarda quepa en numeric(14,2) (decisión A, 2026-10-08). Público porque
    /// la vista previa lo usa tal cual: la caja tiene que ver el mismo 422 antes de cobrar.
    /// </summary>
    /// <remarks>
    /// Basta con el encabezado y los precios: todo importe de línea es ≥ 0 y queda dentro de su suma,
    /// y los pagos tampoco lo pasan (tarjeta y transferencia ≤ total; el efectivo y el cambio, ≤ el
    /// recibido, que ya tiene tope). El precio va aparte porque una cantidad chica lo deja crecer
    /// sin mover el total.
    /// </remarks>
    public static void EnsureAmountsFit(
        IEnumerable<decimal> unitPrices, decimal subtotal, decimal discountAmount, decimal taxAmount, decimal total)
    {
        ArgumentNullException.ThrowIfNull(unitPrices);

        if (subtotal > PosLimits.MaxAmount || discountAmount > PosLimits.MaxAmount
            || taxAmount > PosLimits.MaxAmount || total > PosLimits.MaxAmount
            || unitPrices.Any(price => price > PosLimits.MaxAmount))
        {
            throw new PosDomainException(
                "pos.sale.total_too_large", "The sale total or one of its amounts exceeds the maximum allowed.");
        }
    }

    public void AssignNumber(long value)
    {
        if (SaleNumber.Length > 0)
        {
            throw new InvalidOperationException($"Sale '{Id}' already has number '{SaleNumber}'.");
        }

        SaleNumber = PosSaleNumber.Format(value);
    }

    public IReadOnlyList<PosTaxBreakdownEntry> TaxBreakdown() => _lines
        .GroupBy(line => line.TaxPercentage)
        .OrderBy(group => group.Key)
        .Select(group => new PosTaxBreakdownEntry(
            group.Key,
            VatIncludedLine.Round(group.Sum(line => line.Subtotal)),
            VatIncludedLine.Round(group.Sum(line => line.TaxAmount))))
        .ToArray();

    public void Void(string reason, MemberId by, DateTimeOffset at)
    {
        if (Status == PosSaleStatus.Voided)
        {
            throw new PosDomainException("pos.sale.already_voided", "The sale is already voided.");
        }

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new PosDomainException("pos.sale.void_reason_required", "A void reason is required.");
        }

        Status = PosSaleStatus.Voided;
        VoidReason = trimmed;
        VoidedBy = by;
        VoidedAt = at;
    }

    /// <summary>
    /// Las ocho reglas de pago del spec, en su orden. Con propina los pagos cubren <c>total + tip</c> (spec 911); sin ella es el total.
    /// </summary>
    private static (List<PosPayment> Payments, decimal Change) BuildPayments(
        PosSaleId saleId, decimal total, decimal tip, IReadOnlyList<PosPaymentInput> inputs)
    {
        var due = total + tip;

        if (inputs.Count == 0)
        {
            throw new PosDomainException("pos.sale.payment_required", "A sale needs at least one payment.");
        }

        if (inputs.Count > PosLimits.MaxPayments)
        {
            throw new PosDomainException("pos.sale.too_many_payments", "A sale cannot have more than 5 payments.");
        }

        if (inputs.Count(input => input.Method == PosPaymentMethod.Cash) > 1)
        {
            throw new PosDomainException("pos.sale.duplicate_cash_payment", "A sale takes at most one cash payment.");
        }

        foreach (var input in inputs)
        {
            if (input.Method == PosPaymentMethod.Cash)
            {
                if (input.Amount is not null)
                {
                    throw new PosDomainException(
                        "pos.sale.cash_amount_not_allowed",
                        "A cash payment carries only the tendered amount; the server computes what it applies.");
                }

                if (input.Tendered is not { } tendered || tendered < 0 || tendered > PosLimits.MaxCashAmount
                    || !PosLimits.HasValidScale(tendered))
                {
                    throw new PosDomainException(
                        "pos.sale.tendered_invalid",
                        "The tendered cash must be between 0 and 100000000 with at most 2 decimals.");
                }
            }
            else
            {
                if (input.Amount is not { } amount || amount <= 0 || !PosLimits.HasValidScale(amount))
                {
                    throw new PosDomainException(
                        "pos.sale.payment_amount_invalid",
                        "A card or transfer payment needs an amount greater than 0 with at most 2 decimals.");
                }

                if (input.Tendered is not null)
                {
                    throw new PosDomainException(
                        "pos.sale.tendered_only_for_cash", "Only a cash payment carries a tendered amount.");
                }

                // Antes de sumar: dos importes enormes desbordarían decimal (500 en vez de 422).
                if (amount > due)
                {
                    throw new PosDomainException(
                        "pos.sale.payment_exceeds_total", "A card or transfer gives no change.");
                }
            }
        }

        var nonCash = inputs.Where(input => input.Method != PosPaymentMethod.Cash).Sum(input => input.Amount!.Value);
        if (nonCash > due)
        {
            throw new PosDomainException("pos.sale.payment_exceeds_total", "A card or transfer gives no change.");
        }

        var cashDue = due - nonCash;
        var cash = inputs.SingleOrDefault(input => input.Method == PosPaymentMethod.Cash);
        decimal change;

        if (due == 0)
        {
            // Con total 0 es la única venta cuyo Cash guarda 0. Cualquier billete dejaría un
            // ChangeAmount igual al billete, que el arqueo no distingue de un vuelto real.
            if (cash is null || cash.Tendered!.Value > 0)
            {
                throw new PosDomainException(
                    "pos.sale.tendered_invalid", "A zero-total sale takes a single cash payment of 0.");
            }

            change = 0;
        }
        else if (cashDue > 0)
        {
            if (cash is null || cash.Tendered!.Value < cashDue)
            {
                throw new PosDomainException(
                    "pos.sale.payment_insufficient", "The payments do not cover the sale total.");
            }

            change = cash.Tendered.Value - cashDue;
        }
        else
        {
            if (cash is not null)
            {
                throw new PosDomainException(
                    "pos.sale.cash_payment_unneeded", "The other payments already cover the total.");
            }

            change = 0;
        }

        var tips = SplitTip(inputs, total, cashDue);
        var payments = inputs.Select((input, index) => input.Method == PosPaymentMethod.Cash
            ? PosPayment.Create(
                saleId, index + 1, PosPaymentMethod.Cash, cashDue - tips[index], tips[index], input.Tendered, null)
            : PosPayment.Create(
                saleId, index + 1, input.Method, input.Amount!.Value - tips[index], tips[index], null,
                string.IsNullOrWhiteSpace(input.Reference) ? null : input.Reference.Trim()))
            .ToList();

        return (payments, change);
    }

    /// <summary>
    /// Cuánto de cada pago es propina (spec 911): los pagos cubren primero la venta, los electrónicos en su orden y el efectivo de
    /// último; lo que cada uno trae por encima de lo que faltaba de la venta es propina. Son sumas y restas, así que las partes
    /// cuadran exactas. La posición de cada pago no cambia.
    /// </summary>
    private static decimal[] SplitTip(IReadOnlyList<PosPaymentInput> inputs, decimal total, decimal cashDue)
    {
        var tips = new decimal[inputs.Count];
        var remaining = total;
        foreach (var index in Enumerable.Range(0, inputs.Count)
                     .OrderBy(index => inputs[index].Method == PosPaymentMethod.Cash))
        {
            var paid = inputs[index].Method == PosPaymentMethod.Cash ? cashDue : inputs[index].Amount!.Value;
            var applied = Math.Min(paid, remaining);
            tips[index] = paid - applied;
            remaining -= applied;
        }

        return tips;
    }
}
