using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Customers.UnitTests;

/// <summary>
/// El validador de una fila del Excel de importacion (Fase 5): texto crudo entrando, sin acceso a
/// la base — solo campos obligatorios, longitudes y formato. Resolver Departamento+Ciudad y
/// Clasificacion contra la base es responsabilidad de <c>ImportCustomersHandler</c>, no de este
/// validador, y no se cubre aca.
/// </summary>
public sealed class ExcelCustomerRowRulesTests
{
    private readonly ExcelCustomerRowRules validator = new();

    private static ExcelCustomerRow ValidRow(
        string? cuc = null,
        string? name = "Verde Esencial S.A.S.",
        string? identificationType = "NIT",
        string? identificationNumber = "900.123.456-1",
        string? phone = "3001234567",
        string? email = "compras@verde.co",
        string? address = "Calle 10 # 20-30",
        string? department = "Antioquia",
        string? city = "Medellin",
        string? classification = "Mayorista",
        string? retefuente = null,
        string? vatSurplus = "No",
        string? tags = null) =>
        new(2, cuc, name, null, identificationType, identificationNumber, phone,
            email, address,
            department, city, classification, retefuente, vatSurplus, Tags: tags);

    private static readonly CustomerFieldPolicy Relaxed =
        new(new FieldRequirement(false, true), new FieldRequirement(false, true));

    [Fact]
    public void ARowWithoutDocumentIsValidWhenTheDocumentIsOptional()
    {
        var result = new ExcelCustomerRowRules(Relaxed).Validate(
            ValidRow(identificationType: null, identificationNumber: null));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ARowWithOnlyATypeKeepsTheNumberRequiredCode()
    {
        // Ruling P2: un tipo sin numero conserva identification_number_required, aun con el documento opcional.
        var result = new ExcelCustomerRowRules(Relaxed).Validate(
            ValidRow(identificationType: "NIT", identificationNumber: null));

        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_number_required" &&
            error.PropertyName == nameof(ExcelCustomerRow.IdentificationNumber));
    }

    [Fact]
    public void ACcRowWithLettersFailsWithTheNotNumericCode()
    {
        var result = validator.Validate(ValidRow(identificationType: "CC", identificationNumber: "JUAN PEREZ"));

        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_number_not_numeric" &&
            error.PropertyName == nameof(ExcelCustomerRow.IdentificationNumber));
    }

    [Fact]
    public void APassportRowWithLettersIsValid() =>
        Assert.True(validator.Validate(ValidRow(identificationType: "PASAPORTE", identificationNumber: "AB123")).IsValid);

    [Fact]
    public void ARowWithOnlyANumberIsIncomplete()
    {
        var result = new ExcelCustomerRowRules(Relaxed).Validate(
            ValidRow(identificationType: null, identificationNumber: "123"));

        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_incomplete" &&
            error.PropertyName == nameof(ExcelCustomerRow.IdentificationType));
        Assert.DoesNotContain(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_type_required");
    }

    [Fact]
    public void ARowWithoutDepartmentAndCityIsValidWhenTheCityIsOptional()
    {
        var result = new ExcelCustomerRowRules(Relaxed).Validate(ValidRow(department: null, city: null));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ARowWithACityButNoDepartmentIsStillRejected()
    {
        var result = new ExcelCustomerRowRules(Relaxed).Validate(ValidRow(department: null, city: "Medellin"));

        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.department_required");
    }

    [Fact]
    public void ARowWithADepartmentButNoCityIsStillRejected()
    {
        var result = new ExcelCustomerRowRules(Relaxed).Validate(ValidRow(department: "Antioquia", city: null));

        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.city_required");
    }

    [Fact]
    public void TheDefaultPolicyKeepsTodaysRequiredCodes()
    {
        var result = new ExcelCustomerRowRules().Validate(
            ValidRow(identificationType: null, identificationNumber: null, department: null, city: null));

        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.identification_type_required");
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.identification_number_required");
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.department_required");
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.city_required");
    }

    [Fact]
    public void AnUpdateRowWithBlankDocumentIsValidUnderTheDefaultPolicy()
    {
        var result = validator.Validate(ValidRow(cuc: "CLI08000037", identificationType: null, identificationNumber: null));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void AnUpdateRowWithBlankDepartmentAndCityIsValidUnderTheDefaultPolicy()
    {
        var result = validator.Validate(ValidRow(cuc: "CLI08000037", department: null, city: null));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void AnUpdateRowWithHalfAPairStillFails()
    {
        Assert.Contains(
            validator.Validate(ValidRow(cuc: "CLI08000037", identificationType: null)).Errors,
            error => error.ErrorCode == "customers.import.row.identification_incomplete");
        Assert.Contains(
            validator.Validate(ValidRow(cuc: "CLI08000037", identificationNumber: null)).Errors,
            error => error.ErrorCode == "customers.import.row.identification_number_required");
        Assert.Contains(
            validator.Validate(ValidRow(cuc: "CLI08000037", department: null)).Errors,
            error => error.ErrorCode == "customers.import.row.department_required");
        Assert.Contains(
            validator.Validate(ValidRow(cuc: "CLI08000037", city: null)).Errors,
            error => error.ErrorCode == "customers.import.row.city_required");
    }

    [Fact]
    public void AValidRowPassesEveryRule()
    {
        var result = validator.Validate(ValidRow());

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ARowWithAValidCucPassesEveryRule()
    {
        var result = validator.Validate(ValidRow(cuc: "CLI08000037"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ACucShorterThanTheStableSuffixFails()
    {
        var result = validator.Validate(ValidRow(cuc: "CLI0800"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.cuc_invalid" &&
            error.PropertyName == nameof(ExcelCustomerRow.Cuc));
    }

    [Fact]
    public void AnEmptyNameFailsWithTheRequiredCode()
    {
        var result = validator.Validate(ValidRow(name: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.name_required" &&
            error.PropertyName == nameof(ExcelCustomerRow.Name));
    }

    [Fact]
    public void ANameLongerThanTheLimitFails()
    {
        var result = validator.Validate(ValidRow(name: new string('A', Customer.NameMaxLength + 1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.name_too_long");
    }

    [Fact]
    public void AnEmptyIdentificationNumberFailsWithTheRequiredCode()
    {
        var result = validator.Validate(ValidRow(identificationNumber: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_number_required" &&
            error.PropertyName == nameof(ExcelCustomerRow.IdentificationNumber));
    }

    [Theory]
    [InlineData("NIT")]
    [InlineData("cc")]
    [InlineData("Ce")]
    [InlineData("PASAPORTE")]
    public void EveryWireValueOfIdentificationTypeIsAccepted(string wireValue)
    {
        var result = validator.Validate(ValidRow(identificationType: wireValue));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void AnUnsupportedIdentificationTypeFails()
    {
        var result = validator.Validate(ValidRow(identificationType: "RUT"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_type_invalid");
    }

    [Fact]
    public void AMissingIdentificationTypeFailsWithTheRequiredCodeAndNotTheFormatCode()
    {
        var result = validator.Validate(ValidRow(identificationType: null, identificationNumber: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_type_required");
        Assert.DoesNotContain(result.Errors, error =>
            error.ErrorCode == "customers.import.row.identification_type_invalid");
    }

    [Fact]
    public void AMalformedEmailFails()
    {
        var result = validator.Validate(ValidRow(email: "not-an-email"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.email_invalid");
    }

    // El correo es opcional: una celda vacia no rechaza la fila ni se reporta como formato invalido.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyEmailIsValid(string? email)
    {
        var result = validator.Validate(ValidRow(email: email));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyPhoneFailsWithTheRequiredCode(string? phone)
    {
        var result = validator.Validate(ValidRow(phone: phone));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.phone_required" &&
            error.PropertyName == nameof(ExcelCustomerRow.Phone));
    }

    [Fact]
    public void APhoneLongerThanTheLimitFails()
    {
        var result = validator.Validate(
            ValidRow(phone: new string('1', CustomerContactInfo.PhoneMaxLength + 1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.phone_too_long");
    }

    // La direccion es opcional, igual que en el formulario de alta (CustomerWriteRules): sin calle el
    // cliente nace sin domicilio y sin libreta, como un contacto que solo trae nombre y celular.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ARowWithoutAnAddressIsValid(string? address)
    {
        var result = validator.Validate(ValidRow(address: address));

        Assert.True(result.IsValid);
    }

    // La celda «Etiquetas» (spec 2026-11-17): cada nombre con el largo de una etiqueta, y nunca más de las que un cliente puede
    // tener. Son errores de fila, con su código, para que el lote siga.
    [Fact]
    public void ATagNameLongerThanTheLimitFails()
    {
        var result = validator.Validate(
            ValidRow(tags: "VIP; " + new string('A', Tag.NameMaxLength + 1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.tag_name_too_long" &&
            error.PropertyName == nameof(ExcelCustomerRow.Tags));
    }

    [Fact]
    public void MoreThanTwentyTagsInACellFail()
    {
        var names = string.Join("; ", Enumerable.Range(1, CustomerTagAssignment.MaxPerCustomer + 1).Select(i => $"Etiqueta {i}"));

        var result = validator.Validate(ValidRow(tags: names));

        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.tag_limit_per_customer" &&
            error.PropertyName == nameof(ExcelCustomerRow.Tags));
    }

    [Fact]
    public void ACellWithOnlySeparatorsIsValid()
    {
        Assert.True(validator.Validate(ValidRow(tags: "; ;")).IsValid);
    }

    [Fact]
    public void ATagCellLongerThanTwentyFullTagsFails()
    {
        var twentyFull = string.Join("; ", Enumerable.Range(10, 20).Select(index => index + new string('a', 38)));
        var tooLong = validator.Validate(ValidRow(tags: new string('a', 841)));

        var error = Assert.Single(tooLong.Errors);
        Assert.Equal("customers.import.row.tag_limit_per_customer", error.ErrorCode);
        Assert.Equal(nameof(ExcelCustomerRow.Tags), error.PropertyName);
        Assert.True(validator.Validate(ValidRow(tags: twentyFull)).IsValid);
    }

    [Fact]
    public void AnAddressLongerThanTheLimitFails()
    {
        var result = validator.Validate(
            ValidRow(address: new string('A', CustomerContactInfo.AddressMaxLength + 1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.address_too_long");
    }

    [Fact]
    public void ABusinessNameLongerThanTheLimitFails()
    {
        var tooLong = validator.Validate(ValidRow() with { BusinessName = new string('A', 161) });
        var padded = validator.Validate(ValidRow() with { BusinessName = "  " + new string('A', 160) + "  " });

        var error = Assert.Single(tooLong.Errors);
        Assert.Equal("customers.import.row.business_name_too_long", error.ErrorCode);
        Assert.Equal(nameof(ExcelCustomerRow.BusinessName), error.PropertyName);
        Assert.True(padded.IsValid);
    }

    [Theory]
    [InlineData("a@b")]
    [InlineData("a b@c.co")]
    [InlineData("a@b.")]
    public void AnEmailTheDomainRejectsFails(string email)
    {
        var result = validator.Validate(ValidRow(email: email));

        Assert.Equal("customers.import.row.email_invalid", Assert.Single(result.Errors).ErrorCode);
        Assert.True(validator.Validate(ValidRow(email: " ana@verde.co ")).IsValid);
    }

    [Fact]
    public void AnEmptyDepartmentFails()
    {
        var result = validator.Validate(ValidRow(department: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.department_required");
    }

    [Fact]
    public void AnEmptyCityFails()
    {
        var result = validator.Validate(ValidRow(city: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.city_required");
    }

    [Fact]
    public void AnEmptyClassificationIsValid()
    {
        var result = validator.Validate(ValidRow(classification: null));

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Errors, error =>
            error.ErrorCode == "customers.import.row.classification_required");
    }

    // Las columnas de retencion llevan el nombre de una tasa: el validador de campos no las juzga, las resuelve el handler
    // contra el catalogo del tenant (spec impuestos por tipo §7.4).
    [Fact]
    public void RateColumnsAreNotJudgedByTheFieldRules()
    {
        var result = validator.Validate(ValidRow(retefuente: "IVA 19"));

        Assert.True(result.IsValid);
    }

    // Una fila puede fallar por mas de un motivo a la vez, y el reporte tiene que decir los dos —
    // no solo el primero que encuentre FluentValidation.
    [Fact]
    public void ARowWithSeveralProblemsReportsAllOfThem()
    {
        var result = validator.Validate(ValidRow(name: null, department: null, city: null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.name_required");
        Assert.Contains(result.Errors, error =>
            error.ErrorCode == "customers.import.row.department_required");
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.city_required");
    }

    [Theory]
    [InlineData("NIF")]
    [InlineData("NIE")]
    [InlineData("TAX_ID")]
    public void ACodeOutsideColombiaFailsWithTheInvalidCode(string code)
    {
        var result = validator.Validate(ValidRow(identificationType: code));
        Assert.Contains(result.Errors, error => error.ErrorCode == "customers.import.row.identification_type_invalid");
    }

    [Fact]
    public void TheImportOffersOnlyTheColombianCodes() =>
        Assert.Equal(["NIT", "CC", "CE", "PASAPORTE"], ExcelCustomerRowRules.IdentificationTypes);

    // Tarjeta 846: la fila que apunta a un cliente que ya existe no exige los datos del alta; medio par sigue siendo un error.
    [Fact]
    public void ARowForAnExistingCustomerNeedsNeitherDocumentNorCityButHalfAPairStillFails()
    {
        var rules = ExcelCustomerRowRules.ForExistingCustomer;
        var bare = ValidRow(identificationType: null, identificationNumber: null, department: null, city: null);

        Assert.True(rules.Validate(bare).IsValid);
        Assert.Equal(
            "customers.import.row.identification_number_required",
            Assert.Single(rules.Validate(bare with { IdentificationType = "NIT" }).Errors).ErrorCode);
        Assert.Equal(
            "customers.import.row.department_required",
            Assert.Single(rules.Validate(bare with { City = "Medellin" }).Errors).ErrorCode);
        Assert.Equal(
            "customers.import.row.name_required",
            Assert.Single(rules.Validate(bare with { Name = null }).Errors).ErrorCode);
    }
}
