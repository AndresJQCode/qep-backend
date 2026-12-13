namespace BuildingBlocks.Domain.Banking;

/// <summary>Un banco del catálogo, con su código de compensación.</summary>
public sealed record Bank(string Code, string Name);

/// <summary>La única lista de bancos con su código de compensación, la de «CENIT — Entidades autorizadas» del Banco de la
/// República (nombres tal cual). Es fija y global: un banco nuevo es una entrada más.</summary>
public static class BankCatalog
{
    public const int BankCodeMaxLength = 4;

    /// <summary>Ordenada por nombre (<see cref="StringComparer.OrdinalIgnoreCase"/>): es el orden que ve la pantalla.</summary>
    public static IReadOnlyList<Bank> All { get; } =
    [
        new("1058", "BAN100 S.A"),
        new("1059", "Bancamía"),
        new("1040", "Banco Agrario de Colombia"),
        new("1052", "Banco AV Villas"),
        new("1061", "Banco Bancoomeva"),
        new("1013", "Banco BBVA"),
        new("1032", "Banco BCSC"),
        new("1009", "Banco Citibank"),
        new("1066", "Banco Coopcentral"),
        new("1051", "Banco Davivienda"),
        new("1001", "Banco de Bogotá"),
        new("1023", "Banco de Occidente"),
        new("1062", "Banco Falabella"),
        new("1063", "Banco Finandina"),
        new("1012", "Banco GNB Sudameris"),
        new("1006", "Banco Itaú"),
        new("1070", "Banco Lulo Bank"),
        new("1047", "Banco Mundo Mujer"),
        new("1060", "Banco Pichincha"),
        new("1002", "Banco Popular"),
        new("1069", "Banco Serfinanza"),
        new("1007", "Bancolombia"),
        new("1370", "Coltefinanciera"),
        new("1292", "Confiar Cooperativa Financiera"),
        new("1283", "Cooperativa Financiera de Antioquia"),
        new("1289", "Cotrafa"),
        new("1121", "Financiera JURISCOOP"),
        new("1286", "JFK Cooperativa Financiera"),
        new("1067", "Mibanco"),
        new("1809", "NU COLOMBIA COMPAÑÍA DE FINANCIAMIENTO S.A."),
        new("1019", "Scotiabank - Colpatria"),
    ];

    /// <summary>Busca el banco recortando espacios; el código se compara exacto.</summary>
    public static Bank? Find(string? code)
    {
        var trimmed = code?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? null
            : All.FirstOrDefault(bank => string.Equals(bank.Code, trimmed, StringComparison.Ordinal));
    }

    /// <summary>Busca el banco por su nombre exacto, sin distinguir mayúsculas ni espacios de borde (el criterio de las
    /// migraciones que enlazan texto libre). Las tildes sí cuentan.</summary>
    public static Bank? FindByName(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? null
            : All.FirstOrDefault(bank => string.Equals(bank.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Si el código es el de un banco del catálogo.</summary>
    public static bool IsKnown(string? code) => Find(code) is not null;
}
