using BuildingBlocks.Domain.Taxes;
using Modules.Catalog.Domain;

namespace Modules.Catalog.UnitTests;

public sealed class TaxRateTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now =
        new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreateStartsActive()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);

        Assert.True(taxRate.IsActive);
        Assert.Equal(TenantId, taxRate.TenantId);
        Assert.Equal("IVA general", taxRate.Name);
        Assert.Equal(19, taxRate.Percentage);
        Assert.Equal(1, taxRate.Version);
        Assert.Equal(Now, taxRate.CreatedAt);
        Assert.Equal(Now, taxRate.UpdatedAt);
    }

    // Mismo criterio que Product: el índice único es sobre (tenant_id, name), y " IVA general"
    // contra "IVA general" serían dos filas para lo que una persona lee como la misma tasa.
    [Fact]
    public void CreateTrimsName()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "  IVA general  ", 19, "IVA", "CO", null, null, Now);

        Assert.Equal("IVA general", taxRate.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateRejectsBlankName(string name)
    {
        var error = Assert.Throws<CatalogDomainException>(() =>
            TaxRate.Create(TaxRateId.New(), TenantId, name, 19, "IVA", "CO", null, null, Now));

        Assert.Equal("catalog.tax_rate.name_required", error.Code);
    }

    // La columna es varchar(120). Sin guarda de dominio el valor llega a PostgreSQL y vuelve
    // como 500 server.unexpected, que es la forma de defecto de SDD-CT-06.
    [Fact]
    public void CreateRejectsNameOverOneHundredTwentyCharacters()
    {
        var error = Assert.Throws<CatalogDomainException>(() =>
            TaxRate.Create(TaxRateId.New(), TenantId, new string('a', 121), 19, "IVA", "CO", null, null, Now));

        Assert.Equal("catalog.tax_rate.name_too_long", error.Code);
    }

    // CA-CAT-03-06. El porcentaje sólo tiene sentido dentro de 0..100 (la forma
    // —entero o con fracción— la fija el tipo, D15): un negativo devolvería plata y uno mayor a 100 cobraría
    // más impuesto que el valor de la línea.
    [Theory]
    [InlineData(-1)]
    [InlineData(-19)]
    [InlineData(101)]
    [InlineData(1000)]
    public void CreateRejectsPercentageOutOfRange(int percentage)
    {
        var error = Assert.Throws<CatalogDomainException>(() =>
            TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", percentage, "IVA", "CO", null, null, Now));

        Assert.Equal("catalog.tax_rate.percentage_out_of_range", error.Code);
    }

    // Los dos extremos son válidos y hay que probarlos: 0 es el exento colombiano y 100 es el
    // límite superior. Sin esta prueba, un guard escrito con > y < en vez de >= y <= pasa
    // desapercibido hasta que alguien carga una tasa exenta.
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void CreateAcceptsBoundaryPercentages(int percentage)
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "Exento", percentage, "IVA", "CO", null, null, Now);

        Assert.Equal(percentage, taxRate.Percentage);
    }

    [Fact]
    public void UpdateChangesNameAndPercentageAndAdvancesUpdatedAt()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        var later = Now.AddMinutes(5);

        taxRate.Update("IVA reducido", 5, null, later);

        Assert.Equal("IVA reducido", taxRate.Name);
        Assert.Equal(5, taxRate.Percentage);
        Assert.Equal(later, taxRate.UpdatedAt);
        Assert.Equal(Now, taxRate.CreatedAt);
    }

    // El token de concurrencia nace con el agregado, no se agrega después. Product lo tuvo que
    // sumar en la corrección de la revisión de 4 lentes de CAT-02, donde dos lentes
    // independientes llegaron al mismo lost update.
    [Fact]
    public void UpdateAdvancesTheConcurrencyToken()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);

        taxRate.Update("IVA reducido", 5, null, Now.AddMinutes(5));

        Assert.Equal(2, taxRate.Version);
    }

    [Fact]
    public void UpdateRejectsBlankName()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);

        var error = Assert.Throws<CatalogDomainException>(() =>
            taxRate.Update("  ", 19, null, Now.AddMinutes(5)));

        Assert.Equal("catalog.tax_rate.name_required", error.Code);
    }

    [Fact]
    public void UpdateRejectsPercentageOutOfRange()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);

        var error = Assert.Throws<CatalogDomainException>(() =>
            taxRate.Update("IVA general", 101, null, Now.AddMinutes(5)));

        Assert.Equal("catalog.tax_rate.percentage_out_of_range", error.Code);
    }

    [Fact]
    public void DeactivateTurnsTaxRateInactiveAndAdvancesUpdatedAt()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        var later = Now.AddMinutes(5);

        taxRate.Deactivate(later);

        Assert.False(taxRate.IsActive);
        Assert.Equal(later, taxRate.UpdatedAt);
        Assert.Equal(2, taxRate.Version);
    }

    // CA-CAT-03-09: inactivar dos veces es un error de negocio, no un éxito silencioso.
    [Fact]
    public void DeactivateRejectsAnAlreadyInactiveTaxRate()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        taxRate.Deactivate(Now.AddMinutes(5));

        var error = Assert.Throws<CatalogDomainException>(() =>
            taxRate.Deactivate(Now.AddMinutes(10)));

        Assert.Equal("catalog.tax_rate.already_inactive", error.Code);
    }

    [Fact]
    public void UpdateRejectsAnInactiveTaxRate()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        taxRate.Deactivate(Now.AddMinutes(5));

        var error = Assert.Throws<CatalogDomainException>(() =>
            taxRate.Update("IVA reducido", 5, null, Now.AddMinutes(10)));

        Assert.Equal("catalog.tax_rate.inactive", error.Code);
    }

    // CA-CAT-08-01, en el dominio: activar una tasa inactiva la devuelve a activa y mueve
    // UpdatedAt a la hora de la operacion.
    [Fact]
    public void ActivateTurnsTaxRateActiveAndAdvancesUpdatedAt()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        taxRate.Deactivate(Now.AddMinutes(5));
        var later = Now.AddMinutes(10);

        taxRate.Activate(later);

        Assert.True(taxRate.IsActive);
        Assert.Equal(later, taxRate.UpdatedAt);
    }

    // CA-CAT-08-02: activar algo ya activo es un error de negocio, no un exito silencioso.
    // Espeja DeactivateRejectsAnAlreadyInactiveTaxRate; el codigo se deriva del que ya existe.
    [Fact]
    public void ActivateRejectsAnAlreadyActiveTaxRate()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);

        var error = Assert.Throws<CatalogDomainException>(() =>
            taxRate.Activate(Now.AddMinutes(5)));

        Assert.Equal("catalog.tax_rate.already_active", error.Code);
    }

    // CA-CAT-08-08: Version es el token de concurrencia optimista. Sin el incremento, dos
    // escrituras que se solapan se pisan en silencio y ninguna asercion sobre IsActive lo nota.
    // Create deja 1, Deactivate 2, Activate 3.
    [Fact]
    public void ActivateAdvancesTheConcurrencyToken()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        taxRate.Deactivate(Now.AddMinutes(5));

        taxRate.Activate(Now.AddMinutes(10));

        Assert.Equal(3, taxRate.Version);
    }

    // CA-CAT-08-03, que es el criterio minimo que justifica el slice: sin esto se puede entregar
    // un Activate que responde bien y deja la tasa igual de congelada, porque Update sigue
    // abriendo con EnsureActive().
    [Fact]
    public void ActivateReopensUpdate()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19, "IVA", "CO", null, null, Now);
        taxRate.Deactivate(Now.AddMinutes(5));
        taxRate.Activate(Now.AddMinutes(10));

        taxRate.Update("IVA reducido", 5, null, Now.AddMinutes(15));

        Assert.Equal("IVA reducido", taxRate.Name);
        Assert.Equal(5, taxRate.Percentage);
    }

    private static CatalogDomainException CreateError(
        decimal percentage,
        string type = "IVA",
        string country = "CO",
        decimal? minimumBase = null,
        Guid? cityId = null) =>
        Assert.Throws<CatalogDomainException>(() =>
            TaxRate.Create(TaxRateId.New(), TenantId, "Tasa", percentage, type, country, minimumBase, cityId, Now));

    [Fact]
    public void IvaNineteenIsAccepted()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19m, "IVA", "CO", null, null, Now);

        Assert.Equal(19m, taxRate.Percentage);
        Assert.Equal("IVA", taxRate.Type);
        Assert.Equal("CO", taxRate.Country);
        Assert.Null(taxRate.MinimumBase);
        Assert.Equal(19, taxRate.VatPercentage);
        Assert.False(taxRate.Withholds);
    }

    [Fact]
    public void IvaWithFractionIsRejected() =>
        Assert.Equal("catalog.tax_rate.percentage_not_integer", CreateError(2.5m).Code);

    [Theory]
    [InlineData("Retefuente", 2.5)]
    [InlineData("Retefuente", 0.966)]
    [InlineData("ReteICA", 2.5)]
    [InlineData("ReteICA", 0.966)]
    public void RetentionsAcceptThreeDecimals(string type, double percentage)
    {
        var cityId = type == "ReteICA" ? Guid.CreateVersion7() : (Guid?)null;
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retención", (decimal)percentage, type, "CO", null, cityId, Now);

        Assert.Equal((decimal)percentage, taxRate.Percentage);
        Assert.True(taxRate.Withholds);
    }

    [Fact]
    public void TrailingZerosDoNotCountAsDecimals()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retención", 0.9660m, "Retefuente", "CO", null, null, Now);

        Assert.Equal(0.966m, taxRate.Percentage);
    }

    [Fact]
    public void FourDecimalsAreRejected() =>
        Assert.Equal(
            "catalog.tax_rate.percentage_too_precise",
            CreateError(0.9665m, "Retefuente").Code);

    [Theory]
    [InlineData("Retefuente", "ES")]
    [InlineData("IVA", "PT")]
    [InlineData("Retencion", "CO")]
    public void TypeOfAnotherCountryIsRejected(string type, string country) =>
        Assert.Equal("catalog.tax_rate.type_invalid", CreateError(19m, type, country).Code);

    [Fact]
    public void SpanishIvaTwentyOneIsAccepted()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 21 %", 21m, "IVA", "ES", null, null, Now);

        Assert.Equal("ES", taxRate.Country);
        Assert.Equal(TaxBehavior.Adds, taxRate.Behavior);
    }

    [Fact]
    public void SpanishRetencionAdmitsThreeDecimals()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "IRPF", 15.125m, "Retencion", "ES", null, null, Now);

        Assert.Equal(15.125m, taxRate.Percentage);
        Assert.True(taxRate.Withholds);
    }

    // Una retención española es nacional y sin base: responde lo mismo que el IVA colombiano.
    [Fact]
    public void SpanishRetencionWithMinimumBaseIsRejected() =>
        Assert.Equal(
            "catalog.tax_rate.minimum_base_not_allowed",
            CreateError(15m, "Retencion", "ES", minimumBase: 4m).Code);

    [Fact]
    public void SpanishRetencionWithCityIsRejected() =>
        Assert.Equal(
            "catalog.tax_rate.city_not_allowed",
            CreateError(15m, "Retencion", "ES", cityId: Guid.CreateVersion7()).Code);

    [Fact]
    public void SpanishIvaWithFractionIsRejected() =>
        Assert.Equal("catalog.tax_rate.percentage_not_integer", CreateError(21.5m, "IVA", "ES").Code);

    [Fact]
    public void IvaWithMinimumBaseIsRejected() =>
        Assert.Equal("catalog.tax_rate.minimum_base_not_allowed", CreateError(19m, minimumBase: 4m).Code);

    [Fact]
    public void NegativeMinimumBaseIsRejected() =>
        Assert.Equal(
            "catalog.tax_rate.minimum_base_invalid",
            CreateError(2.5m, "Retefuente", minimumBase: -1m).Code);

    [Fact]
    public void ZeroMinimumBaseIsAccepted()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retención", 2.5m, "Retefuente", "CO", 0m, null, Now);

        Assert.Equal(0m, taxRate.MinimumBase);
    }

    [Theory]
    [InlineData(100.001)]
    [InlineData(-0.5)]
    public void PercentageOutOfRangeKeepsItsCode(double percentage) =>
        Assert.Equal(
            "catalog.tax_rate.percentage_out_of_range",
            CreateError((decimal)percentage, "Retefuente").Code);

    [Fact]
    public void UpdateNeverChangesTypeOrCountry()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "ICA", 0.966m, "ReteICA", "CO", null, Guid.CreateVersion7(), Now);

        taxRate.Update("x", 1.104m, 2m, Now.AddMinutes(1));

        Assert.Equal("ReteICA", taxRate.Type);
        Assert.Equal("CO", taxRate.Country);
        Assert.Equal(2m, taxRate.MinimumBase);
        Assert.Equal(1.104m, taxRate.Percentage);
    }

    [Fact]
    public void UpdateRevalidatesFractionAndMinimumBaseAgainstTheType()
    {
        var iva = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19m, "IVA", "CO", null, null, Now);

        Assert.Equal(
            "catalog.tax_rate.percentage_not_integer",
            Assert.Throws<CatalogDomainException>(() => iva.Update("IVA", 2.5m, null, Now)).Code);
        Assert.Equal(
            "catalog.tax_rate.minimum_base_not_allowed",
            Assert.Throws<CatalogDomainException>(() => iva.Update("IVA", 19m, 3m, Now)).Code);
    }

    [Fact]
    public void CountryIsNormalized()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19m, "IVA", " co ", null, null, Now);

        Assert.Equal("CO", taxRate.Country);
    }

    [Fact]
    public void VatPercentageOfAWithholdingThrows()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retención", 2.5m, "Retefuente", "CO", null, null, Now);

        Assert.Throws<InvalidOperationException>(() => taxRate.VatPercentage);
    }

    // Spec ReteICA por empresa §7.2: el tipo decide el alcance, y el alcance decide si la tasa lleva municipio.
    [Fact]
    public void MunicipalRateWithoutCityIsRejected() =>
        Assert.Equal(
            "catalog.tax_rate.city_required",
            CreateError(0.966m, "ReteICA", minimumBase: null, cityId: null).Code);

    [Theory]
    [InlineData("Retefuente", 2.5)]
    [InlineData("IVA", 19)]
    public void NationalRateWithCityIsRejected(string type, double percentage) =>
        Assert.Equal(
            "catalog.tax_rate.city_not_allowed",
            CreateError((decimal)percentage, type, cityId: Guid.CreateVersion7()).Code);

    [Fact]
    public void MunicipalRateWithCityIsAccepted()
    {
        var city = Guid.CreateVersion7();

        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "ReteICA Bogotá", 0.966m, "ReteICA", "CO", null, city, Now);

        Assert.Equal(city, taxRate.CityId);
        Assert.Equal(TaxScope.Municipal, taxRate.Scope);
    }

    [Fact]
    public void EmptyCityIsRequired() =>
        Assert.Equal(
            "catalog.tax_rate.city_required",
            CreateError(0.966m, "ReteICA", cityId: Guid.Empty).Code);

    [Fact]
    public void UpdateKeepsTheCity()
    {
        var city = Guid.CreateVersion7();
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "ReteICA Bogotá", 0.966m, "ReteICA", "CO", null, city, Now);

        taxRate.Update("ReteICA Bogotá 2", 0.8m, null, Now.AddMinutes(1));

        Assert.Equal(city, taxRate.CityId);
    }

    // Una fila con un tipo que la tabla de países ya no tiene (un país o un tipo retirado) no se puede editar, pero el
    // error tiene que decir por qué, como Behavior, y no ser un NullReferenceException.
    [Fact]
    public void UpdateOfAnUnknownTypeSaysWhy()
    {
        var taxRate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19m, "IVA", "CO", null, null, Now);
        typeof(TaxRate).GetProperty(nameof(TaxRate.Type))!.SetValue(taxRate, "Retirado");

        var error = Assert.Throws<InvalidOperationException>(() => taxRate.Update("IVA", 19m, null, Now));

        Assert.Equal("Unknown tax type 'Retirado' for country 'CO'.", error.Message);
    }

    // Spec 2026-11-18 §4.2: una retención declara a qué líneas aplica, y lo conserva.
    [Fact]
    public void AWithholdingRateKeepsItsScope()
    {
        var taxRate = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retefuente servicios", 4m, "Retefuente", "CO", null, null, Now,
            WithholdingScope.Services);

        Assert.Equal(WithholdingScope.Services, taxRate.AppliesTo);

        taxRate.Update("Retefuente servicios 2", 6m, null, Now.AddMinutes(1));

        Assert.Equal(WithholdingScope.Services, taxRate.AppliesTo);
    }

    // Sólo una retención tiene alcance distinto de All: un IVA no se reparte por tipo de línea.
    [Fact]
    public void AVatRateWithAScopeIsRejected()
    {
        var error = Assert.Throws<CatalogDomainException>(() => TaxRate.Create(
            TaxRateId.New(), TenantId, "IVA bienes", 19m, "IVA", "CO", null, null, Now, WithholdingScope.Goods));

        Assert.Equal("catalog.tax_rate.applies_to_invalid", error.Code);
    }

    [Fact]
    public void ARateWithoutScopeAppliesToAll()
    {
        var vat = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19m, "IVA", "CO", null, null, Now);
        var withholding = TaxRate.Create(
            TaxRateId.New(), TenantId, "Retefuente", 2.5m, "Retefuente", "CO", null, null, Now);

        Assert.Equal(WithholdingScope.All, vat.AppliesTo);
        Assert.Equal(WithholdingScope.All, withholding.AppliesTo);
    }
}
