namespace Modules.Purchases.Domain;

public readonly record struct SupplierProductId(Guid Value)
{
    public static SupplierProductId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
