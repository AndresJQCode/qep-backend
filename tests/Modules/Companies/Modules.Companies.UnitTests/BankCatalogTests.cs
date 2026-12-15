using BuildingBlocks.Domain.Banking;

namespace Modules.Companies.UnitTests;

public sealed class BankCatalogTests
{
    // Los literales salen de la lista «CENIT — Entidades autorizadas» del Banco de la República (spec 2026-12-13, §1).
    private static readonly (string Code, string Name)[] Expected =
    [
        ("1040", "Banco Agrario de Colombia"),
        ("1052", "Banco AV Villas"),
        ("1059", "Bancamía"),
        ("1061", "Banco Bancoomeva"),
        ("1013", "Banco BBVA"),
        ("1032", "Banco BCSC"),
        ("1001", "Banco de Bogotá"),
        ("1023", "Banco de Occidente"),
        ("1051", "Banco Davivienda"),
        ("1062", "Banco Falabella"),
        ("1063", "Banco Finandina"),
        ("1012", "Banco GNB Sudameris"),
        ("1006", "Banco Itaú"),
        ("1070", "Banco Lulo Bank"),
        ("1047", "Banco Mundo Mujer"),
        ("1060", "Banco Pichincha"),
        ("1002", "Banco Popular"),
        ("1069", "Banco Serfinanza"),
        ("1007", "Bancolombia"),
        ("1009", "Banco Citibank"),
        ("1066", "Banco Coopcentral"),
        ("1019", "Scotiabank - Colpatria"),
        ("1058", "BAN100 S.A"),
        ("1067", "Mibanco"),
        ("1370", "Coltefinanciera"),
        ("1292", "Confiar Cooperativa Financiera"),
        ("1283", "Cooperativa Financiera de Antioquia"),
        ("1289", "Cotrafa"),
        ("1286", "JFK Cooperativa Financiera"),
        ("1121", "Financiera JURISCOOP"),
        ("1809", "NU COLOMBIA COMPAÑÍA DE FINANCIAMIENTO S.A."),
    ];

    [Fact]
    public void TheCatalogHasTheThirtyOneBanksWithTheirCenitCodes()
    {
        Assert.Equal(31, BankCatalog.All.Count);
        Assert.Equal(
            Expected.OrderBy(bank => bank.Code, StringComparer.Ordinal),
            BankCatalog.All.Select(bank => (bank.Code, bank.Name)).OrderBy(bank => bank.Code, StringComparer.Ordinal));
    }

    [Fact]
    public void TheCatalogIsSortedByName()
    {
        var names = BankCatalog.All.Select(bank => bank.Name).ToList();

        Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
        // Sin ignorar la caja, «Banco de Bogotá» caía después de «Banco Serfinanza».
        Assert.True(names.IndexOf("Banco de Bogotá") < names.IndexOf("Banco Falabella"));
    }

    [Fact]
    public void FindTrimsTheCode() => Assert.Equal("Bancolombia", BankCatalog.Find(" 1007 ")?.Name);

    [Theory]
    [InlineData("  BANCOLOMBIA ", "1007")]
    [InlineData("banco de bogotá", "1001")]
    public void FindByNameIgnoresCaseAndEdgeSpaces(string name, string code) =>
        Assert.Equal(code, BankCatalog.FindByName(name)?.Code);

    [Theory]
    [InlineData("Banco de Bogota")]
    [InlineData("Bogotá")]
    [InlineData("Bancolombia S.A.")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void FindByNameIsExact(string? name) => Assert.Null(BankCatalog.FindByName(name));

    [Theory]
    [InlineData("Savings", true, BankAccountType.Savings)]
    [InlineData("Checking", true, BankAccountType.Checking)]
    [InlineData("savings", false, default(BankAccountType))]
    [InlineData("0", false, default(BankAccountType))]
    [InlineData("1", false, default(BankAccountType))]
    [InlineData("", false, default(BankAccountType))]
    [InlineData(null, false, default(BankAccountType))]
    public void AccountTypeParsesOnlyTheExactMemberName(string? text, bool expected, BankAccountType type)
    {
        Assert.Equal(expected, BankAccountTypes.TryParse(text, out var parsed));
        Assert.Equal(type, parsed);
    }

    [Theory]
    [InlineData("9999")]
    [InlineData("")]
    [InlineData(null)]
    public void AnUnknownCodeIsNotFound(string? code)
    {
        Assert.Null(BankCatalog.Find(code));
        Assert.False(BankCatalog.IsKnown(code));
    }
}
