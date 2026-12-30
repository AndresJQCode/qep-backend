using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Pricing;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// Cuenta de mesa (specs 905 y 907). Se abre, se mueve, se libera y recibe comandas; todavía no cobra. Es la raíz: las
/// comandas y los platos sólo cambian a través de ella.
/// </summary>
public sealed class TableCheck
{
    private readonly List<KitchenRound> _rounds = [];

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

    public IReadOnlyList<KitchenRound> Rounds => [.. _rounds.OrderBy(round => round.Position)];

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public MemberId? ClosedBy { get; private set; }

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
        RecalculateTotals();
        return round;
    }

    /// <summary>El plato se conserva, ya fuera del total. <paramref name="id"/> tiene que ser de esta cuenta.</summary>
    public CheckItem CancelItem(CheckItemId id, string? reason, MemberId member, DateTimeOffset now)
    {
        EnsureOpen();

        var item = FindItem(id);
        item.Cancel(reason, member, now);
        RecalculateTotals();
        return item;
    }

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

        if (ItemsCount > 0)
        {
            throw new PosDomainException("restaurant.check.has_items", "A check with items cannot be released.");
        }

        Status = TableCheckStatus.Released;
        ClosedAt = now;
        ClosedBy = member;
        return true;
    }

    private void RecalculateTotals()
    {
        var active = _rounds.SelectMany(round => round.Items)
            .Where(item => item.Status != CheckItemStatus.Cancelled)
            .ToList();
        var total = VatIncludedLine.Round(active.Sum(item => item.LineTotal));

        PosSale.EnsureAmountsFit(active.Select(item => item.UnitPrice), total, 0m, 0m, total);

        ItemsCount = active.Count;
        ReadyItemsCount = active.Count(item => item.Status == CheckItemStatus.Ready);
        Total = total;
    }
}
