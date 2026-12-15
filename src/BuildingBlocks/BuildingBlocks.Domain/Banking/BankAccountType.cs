namespace BuildingBlocks.Domain.Banking;

/// <summary>Tipo de cuenta bancaria. Viaja y se guarda por nombre.</summary>
public enum BankAccountType
{
    Savings,
    Checking,
}

public static class BankAccountTypes
{
    /// <summary>Sólo el nombre exacto del miembro: <c>Enum.TryParse</c> aceptaría un número («0», «1») o un valor fuera de
    /// rango.</summary>
    public static bool TryParse(string? text, out BankAccountType type)
    {
        type = default;
        return text is not null
            && Enum.GetNames<BankAccountType>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out type);
    }
}
