using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La tarifa de un rol por moneda (spec 2026-12-22, tarjeta 713): <c>RateIn</c>, <c>RatesOf</c> y la elección de la base en <c>Place</c>.
/// Siempre un COP y un USD distintos (120000 y 35), para que confundir la moneda se note.</summary>
public sealed class ProjectRoleRatesTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static ProjectRole Role(RoleRates rates, string tenantCurrency) =>
        ProjectRole.Create(TenantId, Guid.CreateVersion7(), "Desarrollo", rates, tenantCurrency, false, 1, Now);

    // Un rol que escribió el binario viejo: hourly_rate sin moneda. EF lo materializa así (la propiedad tiene setter privado).
    private static ProjectRole LegacyRole(decimal hourlyRate)
    {
        var role = Role(RoleRates.Of(("COP", hourlyRate)), "COP");
        typeof(ProjectRole).GetProperty(nameof(ProjectRole.Currency))!.SetValue(role, null);
        return role;
    }

    [Fact]
    public void ARoleWithoutCurrencyReadsItsBaseRateInTheTenantCurrency()
    {
        var role = LegacyRole(120_000m);

        Assert.Null(role.Currency);
        Assert.Equal(120_000m, role.RateIn("COP", "COP"));
        Assert.Null(role.RateIn("USD", "COP"));
        // La moneda de la empresa cambió a USD: la cifra sin moneda se lee en la nueva (así era el dato viejo).
        Assert.Equal(120_000m, role.RateIn("USD", "USD"));
        Assert.Null(role.RateIn("COP", "USD"));
    }

    [Fact]
    public void ARoleWithCurrencyReadsEachRateInItsOwnCurrencyWhateverTheTenantCurrencyIs()
    {
        var role = Role(RoleRates.Of(("COP", 120_000m), ("USD", 35m)), "COP");

        Assert.Equal("COP", role.Currency);
        Assert.Equal(120_000m, role.RateIn("COP", "COP"));
        Assert.Equal(35m, role.RateIn("USD", "COP"));
        // Cambiar la moneda de la empresa no convierte ni mueve nada: la cifra en pesos sigue siendo de pesos.
        Assert.Equal(120_000m, role.RateIn("COP", "USD"));
        Assert.Equal(35m, role.RateIn("USD", "USD"));
        Assert.Null(role.RateIn("EUR", "COP"));
    }

    [Fact]
    public void TheBaseIsTheTenantCurrencyWhenItIsAmongTheRates()
    {
        var role = Role(RoleRates.Of(("USD", 35m), ("COP", 120_000m)), "COP");

        Assert.Equal("COP", role.Currency);
        Assert.Equal(120_000m, role.HourlyRate);
        Assert.Equal(["USD"], role.OtherRates.Keys);
        Assert.Equal(35m, role.OtherRates["USD"]);
    }

    [Fact]
    public void WithoutTheTenantCurrencyTheBaseStaysTheOneThatAlreadyWasIfItIsStillThere()
    {
        var role = Role(RoleRates.Of(("USD", 35m), ("COP", 120_000m)), "COP");
        Assert.Equal("COP", role.Currency);

        // La empresa ahora es EUR y no está entre las tarifas: sigue la base de antes (COP), aunque USD venga primero.
        role.Place("Desarrollo", RoleRates.Of(("USD", 36m), ("COP", 121_000m)), "EUR", false, 1, Now);

        Assert.Equal("COP", role.Currency);
        Assert.Equal(121_000m, role.HourlyRate);
        Assert.Equal(36m, role.OtherRates["USD"]);
    }

    [Fact]
    public void WithNeitherTheTenantCurrencyNorTheOldBaseTheFirstReceivedIsTheBase()
    {
        var role = Role(RoleRates.Of(("COP", 120_000m)), "COP");

        role.Place("Desarrollo", RoleRates.Of(("EUR", 30m), ("USD", 35m)), "COP", false, 1, Now);

        Assert.Equal("EUR", role.Currency);
        Assert.Equal(30m, role.HourlyRate);
        Assert.Equal(["USD"], role.OtherRates.Keys);
        Assert.Equal(35m, role.OtherRates["USD"]);
        Assert.Null(role.RateIn("COP", "COP"));
    }

    [Fact]
    public void ARoleWithoutCurrencyThatIsSavedAgainGetsItsCurrencyWritten()
    {
        var role = LegacyRole(120_000m);

        role.Place("Desarrollo", role.RatesOf("COP").With("USD", 35m), "COP", false, 1, Now);

        Assert.Equal("COP", role.Currency);
        Assert.Equal(120_000m, role.HourlyRate);
        Assert.Equal(35m, role.OtherRates["USD"]);
    }

    [Fact]
    public void RatesOfListsTheBaseFirstAndNeverRepeatsIt()
    {
        var role = Role(RoleRates.Of(("USD", 35m), ("COP", 120_000m), ("EUR", 30m)), "COP");

        var rates = role.RatesOf("COP");

        Assert.Equal("COP", rates.Entries[0].Currency);
        Assert.Equal(120_000m, rates.Entries[0].HourlyRate);
        Assert.Equal(["COP", "EUR", "USD"], rates.Entries.Select(entry => entry.Currency).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(3, rates.Entries.Count);
        Assert.Equal(35m, Assert.Single(rates.Entries, entry => entry.Currency == "USD").HourlyRate);
        Assert.Equal(30m, Assert.Single(rates.Entries, entry => entry.Currency == "EUR").HourlyRate);
    }

    [Fact]
    public void RatesOfAnOldRoleAreItsBaseInTheTenantCurrency()
    {
        var rates = LegacyRole(120_000m).RatesOf("COP");

        var only = Assert.Single(rates.Entries);
        Assert.Equal("COP", only.Currency);
        Assert.Equal(120_000m, only.HourlyRate);
    }
}
