namespace Modules.Pos.Domain.Restaurant;

/// <summary>Comanda (spec 907): los platos de una cuenta de mesa enviados juntos.</summary>
public sealed class KitchenRound
{
    private readonly List<CheckItem> _items = [];

    private KitchenRound()
    {
    }

    internal KitchenRound(
        Guid tenantId,
        KitchenRoundId id,
        TableCheckId checkId,
        int position,
        MemberId waiter,
        string waiterName,
        DateTimeOffset sentAt)
    {
        TenantId = tenantId;
        Id = id;
        CheckId = checkId;
        Position = position;
        WaiterId = waiter;
        WaiterName = waiterName;
        SentAt = sentAt;
    }

    public Guid TenantId { get; private set; }

    public KitchenRoundId Id { get; private set; }

    public TableCheckId CheckId { get; private set; }

    /// <summary>El orden de envío dentro de la cuenta, desde 1.</summary>
    public int Position { get; private set; }

    public MemberId WaiterId { get; private set; }

    public string WaiterName { get; private set; } = string.Empty;

    public DateTimeOffset SentAt { get; private set; }

    public IReadOnlyList<CheckItem> Items => [.. _items.OrderBy(item => item.Position)];

    /// <summary>Los platos que pasan por cocina (spec 909), en su orden.</summary>
    public IReadOnlyList<CheckItem> KitchenItems => [.. Items.Where(item => !item.SkipsKitchen)];

    /// <summary>
    /// Si lo pedido es esta misma comanda: los mismos platos, en el mismo orden, con la misma cantidad y nota. Ni el precio ni
    /// el estado cuentan.
    /// </summary>
    public bool IsReplayOf(IReadOnlyList<RequestedCheckItem> requested) =>
        requested.Count == _items.Count
        && Items.Zip(requested).All(pair =>
            pair.First.VariantId == pair.Second.VariantId
            && pair.First.Quantity == pair.Second.Quantity
            && pair.First.Note == CheckItem.NormalizeNote(pair.Second.Note));

    internal void Add(CheckItemInput input, decimal unitPrice, string productName) =>
        _items.Add(new CheckItem(TenantId, Id, _items.Count + 1, input, unitPrice, productName));
}
