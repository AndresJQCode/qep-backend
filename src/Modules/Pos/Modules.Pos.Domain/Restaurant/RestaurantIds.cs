namespace Modules.Pos.Domain.Restaurant;

/// <summary>El id de una cuenta de mesa. Lo pone el cliente: repetirlo no abre otra cuenta (spec 905).</summary>
public readonly record struct TableCheckId(Guid Value);

/// <summary>El id de una comanda. Lo pone el cliente: repetirlo no envía los platos otra vez (spec 907).</summary>
public readonly record struct KitchenRoundId(Guid Value);

/// <summary>El id de un plato de la cuenta.</summary>
public readonly record struct CheckItemId(Guid Value)
{
    public static CheckItemId New() => new(Guid.CreateVersion7());
}
