using FluentValidation;
using Modules.Store.Application;
using Modules.Store.Domain;

namespace Modules.Store.UnitTests;

public sealed class SubmitOrderRequestValidatorTests
{
    private static readonly Guid Department = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly Guid City = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static PublicBillingInput Billing() =>
        new("Ana Pérez", "CC", "123456", "3001234567", "ana@test.co", "Calle 1 # 2-3", "CO", Department, City, null);

    private static PublicShippingInput Shipping() =>
        new(null, "3007654321", "Carrera 9 # 8-7", "CO", Department, City, null);

    private static PublicOrderRequestBody Body(
        PublicBillingInput? billing = null, PublicShippingInput? shipping = null, IReadOnlyList<PublicCartLineRequest>? lines = null) =>
        new(
            Guid.NewGuid(),
            "turnstile-token",
            "COP",
            billing ?? Billing(),
            shipping,
            null,
            true,
            lines ?? [new PublicCartLineRequest(Guid.NewGuid(), 2)]);

    private static List<string> Errors(PublicOrderRequestBody body) =>
        new PublicOrderRequestBodyValidator().Validate(body).Errors.Select(error => error.PropertyName).ToList();

    // Colombia keeps its ids; any other country writes its city.
    private static PublicBillingInput Abroad(string type, string country) =>
        country.Trim().Equals("CO", StringComparison.OrdinalIgnoreCase)
            ? Billing() with { IdentificationType = type, Country = country }
            : Billing() with { IdentificationType = type, Country = country, DepartmentId = null, CityId = null, CityName = "Madrid" };

    [Theory]
    [InlineData("NIF", "ES")]
    [InlineData("NIE", "ES")]
    [InlineData("TAX_ID", "US")]
    [InlineData(" nif ", " es ")]
    public void AnAllowedForeignPairIsValid(string type, string country) => Assert.Empty(Errors(Body(Abroad(type, country))));

    [Theory]
    [InlineData("NIT")]
    [InlineData("CC")]
    [InlineData("CE")]
    public void ANumericTypeWithLettersFailsOnTheNumber(string type) =>
        Assert.Equal(
            ["Billing.IdentificationNumber"],
            Errors(Body(Billing() with { IdentificationType = type, IdentificationNumber = "12345A" })));

    [Fact]
    public void APassportWithLettersIsAccepted() =>
        Assert.Empty(Errors(Body(Billing() with { IdentificationType = "PASAPORTE", IdentificationNumber = "AB123456" })));

    [Fact]
    public void AColombianCcIsValid() => Assert.Empty(Errors(Body()));

    // Spec 2026-12-13 (recoger en tienda): con recogida no viaja bloque de envío.
    [Fact]
    public void AStorePickupWithAShippingBlockIsAValidationError()
    {
        Assert.Equal(["Shipping"], Errors(Body(shipping: Shipping()) with { DeliveryMethod = "StorePickup" }));
        Assert.Empty(Errors(Body(shipping: Shipping()) with { DeliveryMethod = "HomeDelivery" }));
        Assert.Empty(Errors(Body() with { DeliveryMethod = "StorePickup" }));
    }

    [Theory]
    [InlineData("CC", "ES")]
    [InlineData("NIT", "US")]
    [InlineData("TAX_ID", "CO")]
    public void ATypeTheBillingCountryDoesNotAllowFailsOnTheTypeOnly(string type, string country) =>
        Assert.Equal(["Billing.IdentificationType"], Errors(Body(Abroad(type, country))));

    [Fact]
    public void ANifInColombiaFailsWithTheCountryMessage()
    {
        var result = new PublicOrderRequestBodyValidator().Validate(Body(Billing() with { IdentificationType = "NIF" }));
        Assert.Equal("El tipo de documento no es válido para el país.", Assert.Single(result.Errors).ErrorMessage);
    }

    [Fact]
    public void AMalformedCountryIsReportedOnTheCountryAlone()
    {
        var errors = Errors(Body(Abroad("NIF", "COL")));
        Assert.Contains("Billing.Country", errors);
        Assert.DoesNotContain("Billing.IdentificationType", errors);
    }

    [Fact]
    public void AnUnknownTypeKeepsItsMessage() =>
        Assert.Equal("El tipo de documento no es válido.",
            Assert.Single(new PublicOrderRequestBodyValidator().Validate(Body(Billing() with { IdentificationType = "XX" })).Errors).ErrorMessage);

    [Fact]
    public void AFullBodyIsValid() => Assert.Empty(Errors(Body(shipping: Shipping())));

    [Fact]
    public void ABillingBlockWithoutDocumentIsInvalid()
    {
        Assert.Contains("Billing.IdentificationNumber", Errors(Body(Billing() with { IdentificationNumber = " " })));
        Assert.Contains("Billing.IdentificationType", Errors(Body(Billing() with { IdentificationType = "" })));
    }

    [Fact]
    public void AnUnknownIdentificationTypeIsInvalid() =>
        Assert.Contains("Billing.IdentificationType", Errors(Body(Billing() with { IdentificationType = "RUT" })));

    [Fact]
    public void AShippingBlockWithoutPhoneIsInvalid() =>
        Assert.Contains("Shipping.Phone", Errors(Body(shipping: Shipping() with { Phone = "" })));

    [Fact]
    public void ABillingBlockWithoutEmailIsInvalid() =>
        Assert.Contains("Billing.Email", Errors(Body(Billing() with { Email = null! })));

    private static async Task<List<FluentValidation.Results.ValidationFailure>> FailuresAsync(
        PublicOrderRequestBody body, StoreCheckoutFields fields)
    {
        try
        {
            await PublicOrderRequestValidation.ValidateAsync(
                new PublicOrderRequestBodyValidator(), body, fields,
                TestContext.Current.CancellationToken);
            return [];
        }
        catch (ValidationException exception)
        {
            return exception.Errors.ToList();
        }
    }

    private static async Task<List<string>> ErrorsWithAsync(PublicOrderRequestBody body, StoreCheckoutFields fields) =>
        (await FailuresAsync(body, fields)).Select(failure => failure.PropertyName).ToList();

    private static readonly PublicBuyerSignupInput Signup = new("una-contrasena-larga", true);

    [Fact]
    public async Task WithTheEmailRequiredABillingBlockWithoutEmailIsInvalid() =>
        Assert.Contains("Billing.Email", await ErrorsWithAsync(Body(Billing() with { Email = null }), new StoreCheckoutFields(true)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WithTheEmailOptionalABillingBlockWithoutEmailIsValid(string? email) =>
        Assert.Empty(await ErrorsWithAsync(Body(Billing() with { Email = email }), new StoreCheckoutFields(false)));

    [Fact]
    public async Task WithTheEmailOptionalAMalformedEmailIsStillInvalid() =>
        Assert.Equal(
            ["Billing.Email"], await ErrorsWithAsync(Body(Billing() with { Email = "no-es-un-correo" }), new StoreCheckoutFields(false)));

    [Fact]
    public async Task WithTheEmailOptionalAnEmailOver254IsInvalid() =>
        Assert.Equal(
            ["Billing.Email"],
            await ErrorsWithAsync(Body(Billing() with { Email = new string('a', 250) + "@test.co" }), new StoreCheckoutFields(false)));

    [Fact]
    public async Task WithTheEmailOptionalCreateAccountWithoutEmailIsInvalidOnTheEmail() =>
        Assert.Equal(
            ["Billing.Email"],
            await ErrorsWithAsync(Body(Billing() with { Email = null }) with { CreateAccount = Signup }, new StoreCheckoutFields(false)));

    [Fact]
    public async Task WithTheEmailRequiredCreateAccountWithoutEmailReportsTheEmailOnce() =>
        Assert.Equal(
            ["Billing.Email"],
            await ErrorsWithAsync(Body(Billing() with { Email = null }) with { CreateAccount = Signup }, new StoreCheckoutFields(true)));

    // ---- El documento opcional (spec 2026-12-14) ----------------------------------------------------------------------------

    private static PublicOrderRequestBody BodyWithDocument(string? type, string? number) =>
        Body(Billing() with { IdentificationType = type!, IdentificationNumber = number! });

    private static readonly StoreCheckoutFields DocumentOptional = new(EmailRequired: true, DocumentRequired: false);

    [Fact]
    public async Task WithTheDocumentRequiredABillingBlockWithoutDocumentIsInvalidOnBoth()
    {
        var errors = await ErrorsWithAsync(BodyWithDocument(null, null), new StoreCheckoutFields(true, true));

        Assert.Contains("Billing.IdentificationType", errors);
        Assert.Contains("Billing.IdentificationNumber", errors);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("  ", " ")]
    public async Task WithTheDocumentOptionalABillingBlockWithoutDocumentIsValid(string? type, string? number) =>
        Assert.Empty(await ErrorsWithAsync(BodyWithDocument(type, number), DocumentOptional));

    [Fact]
    public async Task WithTheDocumentOptionalATypeWithoutNumberIsInvalidOnTheNumber() =>
        Assert.Equal(["Billing.IdentificationNumber"], await ErrorsWithAsync(BodyWithDocument("CC", null), DocumentOptional));

    [Fact]
    public async Task WithTheDocumentOptionalANumberWithoutTypeIsInvalidOnTheType() =>
        Assert.Equal(["Billing.IdentificationType"], await ErrorsWithAsync(BodyWithDocument(null, "123456"), DocumentOptional));

    [Fact]
    public async Task WithTheDocumentOptionalAnUnknownTypeIsStillInvalid() =>
        Assert.Equal(["Billing.IdentificationType"], await ErrorsWithAsync(BodyWithDocument("RUT", "123456"), DocumentOptional));

    [Fact]
    public async Task WithTheDocumentOptionalLettersInACcAreStillInvalid() =>
        Assert.Equal(["Billing.IdentificationNumber"], await ErrorsWithAsync(BodyWithDocument("CC", "12A45"), DocumentOptional));

    [Fact]
    public async Task WithEmailAndDocumentOptionalABlockWithNeitherIsValid() =>
        Assert.Empty(await ErrorsWithAsync(
            Body(Billing() with { Email = null, IdentificationType = null!, IdentificationNumber = null! }),
            new StoreCheckoutFields(false, false)));

    [Fact]
    public void ABillingEmailWithoutShapeIsInvalid() =>
        Assert.Contains("Billing.Email", Errors(Body(Billing() with { Email = "not-an-email" })));

    [Fact]
    public void AMissingBillingBlockIsInvalidAndDoesNotThrow() =>
        Assert.Contains("Billing", Errors(Body() with { Billing = null! }));

    [Fact]
    public void ANoteOver1000CharactersIsInvalid() =>
        Assert.Contains("Note", Errors(Body() with { Note = new string('a', 1001) }));

    [Fact]
    public void AForeignBlockNeedsACityName() =>
        Assert.Contains("Billing.CityName", Errors(Body(Billing() with { IdentificationType = "NIF", Country = "ES", DepartmentId = null, CityId = null, CityName = null })));

    [Fact]
    public void AForeignBlockWithACityNameIsValid() =>
        Assert.Empty(Errors(Body(Billing() with { IdentificationType = "NIF", Country = "ES", DepartmentId = null, CityId = null, CityName = "Madrid" })));

    [Fact]
    public void AColombianBlockWithHalfTheIdsIsInvalid() =>
        Assert.Contains("Billing.CityId", Errors(Body(Billing() with { CityId = null })));

    [Fact]
    public void AForeignBlockWithIdsIsLeftToTheHandler() =>
        // Ids para otro país no son un error de forma: son city_invalid en el manejador.
        Assert.Empty(Errors(Body(Billing() with { IdentificationType = "NIF", Country = "ES", CityName = null })));

    [Fact]
    public void ACountryThatIsNotTwoLettersIsInvalid() =>
        Assert.Contains("Billing.Country", Errors(Body(Billing() with { Country = "COL" })));

    [Fact]
    public void ACartFollowsTheQuoteLimits()
    {
        Assert.Contains("Lines", Errors(Body(lines: [])));
        Assert.Contains("Lines", Errors(Body(lines: Enumerable.Range(0, 101).Select(_ => new PublicCartLineRequest(Guid.NewGuid(), 1)).ToList())));
        Assert.NotEmpty(Errors(Body(lines: [new PublicCartLineRequest(Guid.NewGuid(), 100_001)])));
        Assert.NotEmpty(Errors(Body(lines: [new PublicCartLineRequest(Guid.Empty, 1)])));
    }

    [Fact]
    public void AMissingCurrencyIsNotAShapeError() =>
        // La moneda ausente es store.public.currency_invalid del manejador, nunca validation.failed.
        Assert.Empty(Errors(Body() with { Currency = null }));

    [Fact]
    public void AMissingTokenIsInvalid() =>
        Assert.Contains("TurnstileToken", Errors(Body() with { TurnstileToken = "" }));

    [Fact]
    public void ACreateAccountWithAShortPasswordFailsOnCreateAccountPassword()
    {
        Assert.Contains("CreateAccount.Password", Errors(Body() with { CreateAccount = new PublicBuyerSignupInput("corta-123", true) }));
        Assert.Contains("CreateAccount.Password", Errors(Body() with { CreateAccount = new PublicBuyerSignupInput(new string('a', 129), true) }));
        Assert.Contains("CreateAccount.Password", Errors(Body() with { CreateAccount = new PublicBuyerSignupInput(null!, true) }));
    }

    [Fact]
    public void ACreateAccountPasswordAtTheLimitsIsValid()
    {
        Assert.Empty(Errors(Body() with { CreateAccount = new PublicBuyerSignupInput(new string('a', 10), true) }));
        Assert.Empty(Errors(Body() with { CreateAccount = new PublicBuyerSignupInput(new string('a', 128), true) }));
    }

    [Fact]
    public void ACreateAccountWithoutPolicyAcceptanceFails() =>
        Assert.Contains(
            "CreateAccount.AcceptsDataPolicy",
            Errors(Body() with { CreateAccount = new PublicBuyerSignupInput("una-contrasena-larga", false) }));

    [Fact]
    public void CreateAccountTogetherWithUpdateProfileFails() =>
        Assert.Contains(
            "CreateAccount",
            Errors(Body() with { CreateAccount = new PublicBuyerSignupInput("una-contrasena-larga", true), UpdateProfile = true }));

    [Fact]
    public void NoBuyerFieldsStillPasses()
    {
        Assert.Empty(Errors(Body()));
        Assert.Empty(Errors(Body() with { UpdateProfile = true }));
    }
}
