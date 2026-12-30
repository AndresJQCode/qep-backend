using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Pricing;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// Cuenta de mesa (specs 905, 907 y 911). Se abre, se mueve, se libera, recibe comandas y se cobra. Es la raíz: las
/// comandas y los platos sólo cambian a través de ella.
/// </summary>
public sealed class TableCheck
{
    private readonly List<KitchenRound> _rounds = [];

    /// <summary>
    /// La regla con que se cobra una cuenta: el precio de cada plato ya se redondeó al enviarlo, así que sobre 2 decimales esto es
    /// la identidad. Con la regla vigente del tenant, cambiarla después movería el precio que el cliente vio.
    /// </summary>
    public static readonly PriceRounding FixedPrices = new(2, PriceRoundingMode.Nearest);

    private TableCheck()
    {
    }

    public TableCheckId Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TableId { get; private set; }

    /// <summary>La mesa con la que se abrió: reconoce el reintento de una apertura aunque la cuenta ya se haya movido.</summary>
    public Guid OpenedTableId { get; private set; }

    /// <summary>Foto del nombre: la mesa se puede quitar del salón cuando queda libre.</summary>
    public string TableName { get; private set; } = string.Empty;

    public int GuestCount { get; private set; }

    public MemberId WaiterId { get; private set; }

    public string WaiterName { get; private set; } = string.Empty;

    public TableCheckStatus Status { get; private set; }

    /// <summary>Cuántos platos sin cancelar tiene; con todos cancelados la cuenta se puede liberar.</summary>
    public int ItemsCount { get; private set; }

    /// <summary>Cuántos platos están listos y sin entregar (spec 909): el salón lo pinta sin cargar los platos.</summary>
    public int ReadyItemsCount { get; private set; }

    /// <summary>La moneda de los precios. Nula hasta la primera comanda; después no cambia.</summary>
    public string? Currency { get; private set; }

    /// <summary>La suma de los platos sin cancelar, con los impuestos incluidos.</summary>
    public decimal Total { get; private set; }

    /// <summary>Lo ya cobrado de los platos sin cancelar (spec 913); se calcula con los demás contadores.</summary>
    public decimal PaidTotal { get; private set; }

    /// <summary>Lo que falta por pagar. Una cuenta que no está abierta no debe nada.</summary>
    public decimal RemainingTotal => Status == TableCheckStatus.Open ? Total - PaidTotal : 0m;

    public IReadOnlyList<KitchenRound> Rounds => [.. _rounds.OrderBy(round => round.Position)];

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public MemberId? ClosedBy { get; private set; }

    /// <summary>Cuándo pidieron la cuenta; nula si no la han pedido o si desde entonces se envió otra comanda.</summary>
    public DateTimeOffset? BillRequestedAt { get; private set; }

    public static TableCheck Open(
        TableCheckId id,
        Guid tenantId,
        DiningTable table,
        int guestCount,
        MemberId waiter,
        string waiterName,
        DateTimeOffset now) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            TableId = table.Id,
            OpenedTableId = table.Id,
            TableName = table.Name,
            GuestCount = guestCount,
            WaiterId = waiter,
            WaiterName = waiterName,
            Status = TableCheckStatus.Open,
            OpenedAt = now,
        };

    public bool IsReplayOf(Guid tableId, MemberId waiter) => OpenedTableId == tableId && WaiterId == waiter;

    public KitchenRound? FindRound(KitchenRoundId id) => _rounds.SingleOrDefault(round => round.Id == id);

    /// <summary>Enviar, cancelar y mover sólo caben en una cuenta abierta.</summary>
    public void EnsureOpen()
    {
        if (Status != TableCheckStatus.Open)
        {
            throw new PosDomainException("restaurant.check.closed", "The check is no longer open.");
        }
    }

    /// <summary>Guarda cada plato con la foto de su producto y con el precio redondeado con la regla: ya no cambian.</summary>
    public KitchenRound SendRound(
        KitchenRoundId id,
        IReadOnlyList<CheckItemInput> items,
        string currency,
        PriceRounding rounding,
        MemberId waiter,
        string waiterName,
        DateTimeOffset now)
    {
        EnsureOpen();

        Currency ??= currency;
        var round = new KitchenRound(TenantId, id, Id, _rounds.Count + 1, waiter, waiterName, now);
        foreach (var input in items)
        {
            round.Add(
                input,
                VatIncludedLine.ChargedListPrice(input.UnitPrice, rounding),
                SnapshotText.Fit(input.ProductName, PosSaleLine.ProductNameMaxLength));
        }

        _rounds.Add(round);
        // La mesa siguió consumiendo: la cuenta que se llevó ya no sirve.
        BillRequestedAt = null;
        RecalculateTotals();
        return round;
    }

    /// <summary>
    /// El plato se conserva, ya fuera del total. <paramref name="id"/> tiene que ser de esta cuenta. Si con eso no queda nada por
    /// pagar y algo se había pagado, la cuenta se cierra: no habría cómo liberarla ni qué cobrar.
    /// </summary>
    public CheckItem CancelItem(CheckItemId id, string? reason, MemberId member, DateTimeOffset now)
    {
        EnsureOpen();

        var item = FindItem(id);
        item.Cancel(reason, member, now);
        RecalculateTotals();
        if (ActiveItems().Any(candidate => candidate.PaidQuantity > 0))
        {
            CloseIfPaid(member, now);
        }

        return item;
    }

    public bool HasItem(CheckItemId id) =>
        _rounds.SelectMany(round => round.Items).Any(candidate => candidate.Id == id);

    public decimal RemainingQuantityOf(CheckItem item) => Owes(item) ? item.UnpaidQuantity : 0m;

    public decimal RemainingAmountOf(CheckItem item) => Owes(item) ? item.UnpaidAmount : 0m;

    private bool Owes(CheckItem item) => Status == TableCheckStatus.Open && item.Status != CheckItemStatus.Cancelled;

    /// <summary><paramref name="id"/> tiene que ser de esta cuenta.</summary>
    public CheckItem FindItem(CheckItemId id) =>
        _rounds.SelectMany(round => round.Items).SingleOrDefault(candidate => candidate.Id == id)
        ?? throw new InvalidOperationException($"Check item '{id.Value}' is not part of check '{Id.Value}'.");

    /// <returns><c>false</c> si ya estaba listo.</returns>
    public bool MarkItemReady(CheckItemId id, MemberId member, DateTimeOffset now)
    {
        // Primero el estado del plato: un cancelado responde invalid_status aunque la cuenta ya esté liberada, y el reintento de lo
        // ya marcado no falla.
        var item = FindItem(id);
        if (!item.CanMarkReady())
        {
            return false;
        }

        EnsureOpen();
        item.MarkReady(member, now);
        RecalculateTotals();
        return true;
    }

    /// <returns><c>false</c> si ya estaba entregado.</returns>
    public bool MarkItemServed(CheckItemId id, MemberId member, DateTimeOffset now)
    {
        var item = FindItem(id);
        if (!item.CanMarkServed())
        {
            return false;
        }

        EnsureOpen();
        item.MarkServed(member, now);
        RecalculateTotals();
        return true;
    }

    /// <returns><c>false</c> si ya estaba en esa mesa.</returns>
    public bool MoveTo(DiningTable table)
    {
        EnsureOpen();

        if (TableId == table.Id)
        {
            return false;
        }

        TableId = table.Id;
        TableName = table.Name;
        return true;
    }

    /// <returns><c>false</c> si ya estaba liberada.</returns>
    public bool Release(MemberId member, DateTimeOffset now)
    {
        if (Status == TableCheckStatus.Released)
        {
            return false;
        }

        // Una cuenta cobrada ya no está abierta, aunque conserve sus platos.
        EnsureOpen();

        if (ItemsCount > 0)
        {
            throw new PosDomainException("restaurant.check.has_items", "A check with items cannot be released.");
        }

        Status = TableCheckStatus.Released;
        ClosedAt = now;
        ClosedBy = member;
        return true;
    }

    /// <summary>
    /// Los platos sin cancelar, por comanda y, en ella, por posición. Es un método y no una propiedad para que EF no lo tome por
    /// otra relación.
    /// </summary>
    public IReadOnlyList<CheckItem> ActiveItems() =>
        [.. Rounds.SelectMany(round => round.Items).Where(item => item.Status != CheckItemStatus.Cancelled)];

    /// <summary>
    /// El valor sin impuestos de lo que falta por pagar, el mismo subtotal que tendrá la venta que lo cobre: la base de la propina
    /// sugerida.
    /// </summary>
    public decimal RemainingNetTotal(Func<int, int> effectiveTaxPercentage) =>
        VatIncludedLine.Round(ActiveItems().Sum(item => VatIncludedLine.Compute(
            1m, RemainingAmountOf(item), 0m, effectiveTaxPercentage(item.TaxPercentage), FixedPrices).Subtotal));

    /// <summary>
    /// Lo que se va a cobrar y lo que se mira antes, en este orden: cuenta abierta, platos cancelados, ya pagados, entregados,
    /// moneda de la caja y total que vio el cajero. Sin selección toma todo lo que falta. No cambia nada. Cada plato elegido tiene
    /// que ser de esta cuenta y venir una sola vez.
    /// </summary>
    /// <returns>En el orden de <see cref="ActiveItems"/>, que es el del tiquete.</returns>
    public IReadOnlyList<CheckItemCharge> SelectForCharge(
        IReadOnlyList<CheckItemSelection>? selection, string currency, decimal expectedTotal)
    {
        EnsureOpen();
        var chosen = selection is null ? Unpaid() : Chosen(selection);

        if (chosen.Any(pair => pair.Item.Status is CheckItemStatus.Sent or CheckItemStatus.Ready))
        {
            throw new PosDomainException("restaurant.check.pending_items", "Some items have not been served yet.");
        }

        if (Currency is not null && !string.Equals(Currency, currency, StringComparison.Ordinal))
        {
            throw new PosDomainException(
                "restaurant.check.currency_mismatch", "The cash session is in another currency than the check.");
        }

        var charges = chosen
            .Select(pair => new CheckItemCharge(pair.Item, pair.Quantity, pair.Item.AmountOf(pair.Quantity)))
            .ToList();
        if (VatIncludedLine.Round(charges.Sum(charge => charge.Amount)) != expectedTotal)
        {
            throw new PosDomainException("restaurant.check.total_changed", "The check total changed.");
        }

        return charges;
    }

    private List<(CheckItem Item, decimal Quantity)> Unpaid() =>
        [.. ActiveItems().Where(item => item.UnpaidQuantity > 0).Select(item => (item, item.UnpaidQuantity))];

    private List<(CheckItem Item, decimal Quantity)> Chosen(IReadOnlyList<CheckItemSelection> selection)
    {
        var picked = selection.Select(chosen => (Item: FindItem(chosen.ItemId), chosen.Quantity)).ToList();
        if (picked.Any(pair => pair.Item.Status == CheckItemStatus.Cancelled))
        {
            throw new PosDomainException("restaurant.item.already_cancelled", "The item is already cancelled.");
        }

        var overPaid = Enumerable.Range(0, picked.Count)
            .Where(index => picked[index].Quantity > picked[index].Item.UnpaidQuantity)
            .ToList();
        if (overPaid.Count > 0)
        {
            throw SplitException.ItemAlreadyPaid(overPaid);
        }

        return [.. ActiveItems().SelectMany(item => picked.Where(pair => pair.Item == item))];
    }

    /// <summary>
    /// Paga lo que devolvió <see cref="SelectForCharge"/> y, si no queda cantidad por pagar en ningún plato, cierra la cuenta; la
    /// mesa queda libre.
    /// </summary>
    /// <returns><c>true</c> si la cuenta quedó cerrada.</returns>
    public bool Charge(IReadOnlyList<CheckItemCharge> charges, MemberId member, DateTimeOffset now)
    {
        EnsureOpen();
        foreach (var charge in charges)
        {
            charge.Item.Pay(charge.Quantity, charge.Amount);
        }

        RecalculateTotals();
        return CloseIfPaid(member, now);
    }

    /// <summary>
    /// Al anular una venta de esta cuenta (spec 913): con la cuenta abierta, lo que pagó vuelve a faltar, porque los platos se
    /// consumieron y el dinero se devolvió. Cerrada no se toca: anular no reabre la mesa.
    /// </summary>
    /// <returns><c>true</c> si devolvió algo.</returns>
    public bool ReturnPayment(PosSale sale)
    {
        if (Status != TableCheckStatus.Open)
        {
            return false;
        }

        var paid = sale.Lines.Where(line => line.CheckItemId is not null).ToList();
        foreach (var line in paid)
        {
            FindItem(line.CheckItemId!.Value).ReturnPayment(line.Quantity, line.LineTotal);
        }

        if (paid.Count == 0)
        {
            return false;
        }

        RecalculateTotals();
        return true;
    }

    // Por cantidad y no por importe: un plato de precio 0 también falta.
    private bool CloseIfPaid(MemberId member, DateTimeOffset now)
    {
        if (ActiveItems().Any(item => item.UnpaidQuantity > 0))
        {
            return false;
        }

        Status = TableCheckStatus.Charged;
        ClosedAt = now;
        ClosedBy = member;
        return true;
    }

    /// <returns><c>false</c> si ya estaba pedida.</returns>
    public bool RequestBill(DateTimeOffset now)
    {
        EnsureOpen();

        if (BillRequestedAt is not null)
        {
            return false;
        }

        BillRequestedAt = now;
        return true;
    }

    private void RecalculateTotals()
    {
        var active = ActiveItems();
        var total = VatIncludedLine.Round(active.Sum(item => item.LineTotal));

        PosSale.EnsureAmountsFit(active.Select(item => item.UnitPrice), total, 0m, 0m, total);

        PaidTotal = VatIncludedLine.Round(active.Sum(item => item.PaidAmount));
        ItemsCount = active.Count;
        ReadyItemsCount = active.Count(item => item.Status == CheckItemStatus.Ready);
        Total = total;
    }
}
