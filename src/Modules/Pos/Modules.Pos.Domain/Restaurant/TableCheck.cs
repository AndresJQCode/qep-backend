namespace Modules.Pos.Domain.Restaurant;

/// <summary>Cuenta de mesa (spec 905). Se abre, se mueve y se libera; todavía no cobra ni tiene consumo.</summary>
public sealed class TableCheck
{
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

    /// <summary>Cuántos platos tiene. Nada lo mueve todavía: lo hace la rebanada de comandas.</summary>
    public int ItemsCount { get; private set; }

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

    /// <returns><c>false</c> si ya estaba en esa mesa.</returns>
    public bool MoveTo(DiningTable table, DateTimeOffset now)
    {
        if (Status != TableCheckStatus.Open)
        {
            throw new PosDomainException("restaurant.check.closed", "A released check cannot be moved.");
        }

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
}
