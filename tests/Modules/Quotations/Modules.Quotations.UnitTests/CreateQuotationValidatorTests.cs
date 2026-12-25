using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Crear una cotización acepta el documento entero (spec 2026-10-18 §7.3), así que sus reglas de campo son las
/// del guardado más el cliente, y la identificación de la facturación se sigue exigiendo como hoy.
/// </summary>
public sealed class CreateQuotationValidatorTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();

    [Fact]
    public async Task ARepeatedProductIsAFieldError()
    {
        var productId = Guid.CreateVersion7();

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command(new(productId, 1m), new(productId, 2m)), TestContext.Current.CancellationToken);

        Assert.Contains(result.Errors, error => error.PropertyName == "Items");
    }

    [Fact]
    public async Task AZeroQuantityIsAFieldError()
    {
        var result = await new CreateQuotationValidator().ValidateAsync(
            Command(new QuotationItemAddition(Guid.CreateVersion7(), 0m)), TestContext.Current.CancellationToken);

        Assert.Contains(result.Errors, error => error.PropertyName == "Items[0].Quantity");
    }

    [Fact]
    public async Task AnEmptyProductIsAFieldError()
    {
        var result = await new CreateQuotationValidator().ValidateAsync(
            Command(new QuotationItemAddition(Guid.Empty, 1m)), TestContext.Current.CancellationToken);

        Assert.Contains(result.Errors, error => error.PropertyName == "Items[0].VariantId");
    }

    [Fact]
    public async Task AnEmptyClientIsAFieldError()
    {
        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { ClientId = Guid.Empty }, TestContext.Current.CancellationToken);

        Assert.Contains(result.Errors, error => error.PropertyName == "ClientId");
    }

    // D-L3: el backend no exige líneas al crear; lo pide la pantalla.
    [Fact]
    public async Task NoItemsIsValid()
    {
        var result = await new CreateQuotationValidator().ValidateAsync(
            Command(), TestContext.Current.CancellationToken);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ABillingPartyWithoutIdentificationIsAFieldError()
    {
        var parties = new QuotationPartiesRequest(
            new QuotationPartyRequest(
                "Distribuciones Andinas S.A.S.", IdentificationNumber: null, null, null, null, null, null),
            null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        Assert.Contains(result.Errors, error => error.PropertyName == "Parties.Billing.IdentificationNumber");
    }

    // Spec 2026-12-24 (756), CA-1: una cotización de proyecto sólo se crea desde Proyectos, y el 422 trae el campo.
    [Theory]
    [InlineData("Project", "Las cotizaciones de proyecto se crean desde Proyectos.")]
    [InlineData("project", "Las cotizaciones de proyecto se crean desde Proyectos.")]
    [InlineData("Budget", "El tipo de cotización debe ser Standard.")]
    [InlineData("", "El tipo de cotización debe ser Standard.")]
    [InlineData("1", "El tipo de cotización debe ser Standard.")]
    public async Task AProjectOrUnknownKindIsAFieldErrorInCreationAndPreview(string kind, string message)
    {
        var token = TestContext.Current.CancellationToken;

        var create = await new CreateQuotationValidator().ValidateAsync(Command() with { Kind = kind }, token);
        var preview = await new PreviewNewQuotationValidator().ValidateAsync(PreviewQuery(kind), token);

        foreach (var result in new[] { create, preview })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal(("Kind", message), (error.PropertyName, error.ErrorMessage));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Standard")]
    [InlineData("standard")]
    public async Task AStandardOrAbsentKindIsValid(string? kind)
    {
        var token = TestContext.Current.CancellationToken;

        var create = await new CreateQuotationValidator().ValidateAsync(Command() with { Kind = kind }, token);
        var preview = await new PreviewNewQuotationValidator().ValidateAsync(PreviewQuery(kind), token);

        Assert.True(create.IsValid);
        Assert.True(preview.IsValid);
    }

    private static PreviewNewQuotationQuery PreviewQuery(string? kind) =>
        new(TenantId, ClientId, null, null, null, null, null, [], null, false, Kind: kind);

    private static QuotationPartyRequest Party(string type, string? country, string? cityName = null) =>
        new("Otra S.L.", "12345678Z", null, null, null, null, null, IdentificationType: type, Country: country, CityName: cityName);

    [Theory]
    [InlineData("NIF", "ES", "Madrid")]
    [InlineData("NIE", "ES", "Madrid")]
    [InlineData("TAX_ID", "US", "Miami")]
    [InlineData("CC", null, null)]
    public async Task AnAllowedBillingPairIsAccepted(string type, string? country, string? cityName)
    {
        var parties = new QuotationPartiesRequest(Party(type, country, cityName), null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "Parties.Billing.IdentificationType");
    }

    [Theory]
    [InlineData("NIT", "ACME SAS")]
    [InlineData("CC", "12A45")]
    [InlineData("CE", "abc")]
    public async Task ALetteredNumberForANumericTypeIsAFieldError(string type, string number)
    {
        var parties = new QuotationPartiesRequest(Party(type, null) with { IdentificationNumber = number }, null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationNumber");
        Assert.Equal(BuildingBlocks.Domain.Identification.DocumentNumberFormat.NumericTypesMessage, error.ErrorMessage);
    }

    [Theory]
    [InlineData("NIT", "900.123.456-1")]
    [InlineData("PASAPORTE", "AB123")]
    public async Task ANumberTheTypeAllowsHasNoNumberError(string type, string number)
    {
        var parties = new QuotationPartiesRequest(Party(type, null) with { IdentificationNumber = number }, null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationNumber");
    }

    [Theory]
    [InlineData("CC", "ES", "Madrid")]
    [InlineData("NIF", null, null)]
    [InlineData("TAX_ID", "CO", null)]
    public async Task ABillingTypeItsCountryDoesNotAllowIsAFieldError(string type, string? country, string? cityName)
    {
        var parties = new QuotationPartiesRequest(Party(type, country, cityName), null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationType");
        Assert.Equal("The identification type is not allowed for the country.", error.ErrorMessage);
    }

    [Fact]
    public async Task AMalformedCountryLeavesTheTypeAlone()
    {
        var parties = new QuotationPartiesRequest(Party("NIF", "ESP", "Madrid"), null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationType");
    }

    [Fact]
    public async Task AnUnknownTypeIsOnlyTheKnownCodeError()
    {
        var parties = new QuotationPartiesRequest(Party("XX", "ES", "Madrid"), null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationType");
        Assert.DoesNotContain("not allowed for the country", error.ErrorMessage);
    }

    [Fact]
    public async Task AnUnknownBillingTypeNamesTheNewCodes()
    {
        var parties = new QuotationPartiesRequest(Party("XX", null), null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Parties.Billing.IdentificationType");
        Assert.Contains("NIF", error.ErrorMessage);
    }

    private static CreateQuotationCommand Command(params QuotationItemAddition[] items) =>
        new(TenantId, ClientId, ValidUntil: null, PaymentMethod: null, Notes: null, Parties: null,
            BillingAccount: null, Items: items);

    // Spec 2026-11-27: el país de quien se factura no se asume; se exige con el campo en errors al crear.
    [Fact]
    public async Task ANamedBillingPartyWithoutCountryIsAFieldError()
    {
        var parties = new QuotationPartiesRequest(
            new QuotationPartyRequest("Otra S.A.S.", "900123456", null, null, null, null, null, IdentificationType: "NIT"),
            null);

        var result = await new CreateQuotationValidator().ValidateAsync(
            Command() with { Parties = parties }, TestContext.Current.CancellationToken);

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Parties.Billing.Country");
        Assert.Equal("The country is required when billing to someone else.", error.ErrorMessage);
    }

    [Fact]
    public async Task ANamedBillingPartyWithACountryOrWithoutNameHasNoCountryError()
    {
        var named = new QuotationPartiesRequest(
            new QuotationPartyRequest("Otra S.A.S.", "900123456", null, null, null, null, null, IdentificationType: "NIT", Country: "CO"),
            null);
        var unnamed = new QuotationPartiesRequest(new QuotationPartyRequest(null, null, null, null, null, null, null), null);

        foreach (var parties in new[] { named, unnamed })
        {
            var result = await new CreateQuotationValidator().ValidateAsync(
                Command() with { Parties = parties }, TestContext.Current.CancellationToken);

            Assert.DoesNotContain(result.Errors, e => e.PropertyName == "Parties.Billing.Country");
        }
    }
}
