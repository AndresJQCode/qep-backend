using Modules.Customers.Domain;
using static Modules.Customers.UnitTests.CustomerDomainFixtures;

namespace Modules.Customers.UnitTests;

/// <summary>
/// Spec 2026-10-26: el tipo de persona del cliente y la regla «jurídica colombiana sólo con NIT».
/// </summary>
public sealed class CustomerPersonTypeTests
{
    private static CustomersDomainException Fails(Action action) =>
        Assert.Throws<CustomersDomainException>(action);

    [Theory]
    [InlineData(PersonType.Natural, IdentificationType.Cc)]
    [InlineData(PersonType.Natural, IdentificationType.Nit)]
    [InlineData(PersonType.Juridica, IdentificationType.Nit)]
    public void CreateKeepsAConsistentPersonType(PersonType type, IdentificationType document)
    {
        var customer = Create(document, type);

        Assert.Equal(type, customer.PersonType);
    }

    [Fact]
    public void CreateWithoutPersonTypeIsAllowed()
    {
        var customer = Create(IdentificationType.Cc, null);

        Assert.Null(customer.PersonType);
    }

    [Theory]
    [InlineData(IdentificationType.Cc)]
    [InlineData(IdentificationType.Ce)]
    [InlineData(IdentificationType.Pasaporte)]
    public void AColombianJuridicaWithoutNitIsRejectedOnCreate(IdentificationType document)
    {
        var exception = Fails(() => Create(document, PersonType.Juridica));

        Assert.Equal("customers.customer.person_type_requires_nit", exception.Code);
        Assert.Equal(["IdentificationType"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void AForeignJuridicaWithANieIsAccepted()
    {
        var customer = Create(IdentificationType.Nie, PersonType.Juridica, Spanish());

        Assert.Equal(PersonType.Juridica, customer.PersonType);
    }

    [Fact]
    public void AForeignJuridicaCustomerMayKeepANif()
    {
        var customer = Create(IdentificationType.Nif, PersonType.Juridica, Spanish());

        Assert.Equal(PersonType.Juridica, customer.PersonType);
    }

    [Theory]
    [InlineData(IdentificationType.CedFis)]
    [InlineData(IdentificationType.Dimex)]
    [InlineData(IdentificationType.Pasaporte)]
    public void ACostaRicanJuridicaWithoutCedJurIsRejected(IdentificationType document)
    {
        var exception = Fails(() => Create(document, PersonType.Juridica, CostaRican()));

        Assert.Equal("customers.customer.person_type_requires_ced_jur", exception.Code);
        Assert.Equal(["IdentificationType"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void ACostaRicanJuridicaWithCedJurIsAccepted()
    {
        var customer = Create(IdentificationType.CedJur, PersonType.Juridica, CostaRican());

        Assert.Equal(PersonType.Juridica, customer.PersonType);
    }

    [Fact]
    public void ANaturalPersonCannotUseCedJur()
    {
        var exception = Fails(() => Create(IdentificationType.CedJur, PersonType.Natural, CostaRican()));

        Assert.Equal("customers.customer.ced_jur_requires_juridica", exception.Code);
        Assert.Equal(["IdentificationType"], exception.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(IdentificationType.CedFis)]
    [InlineData(IdentificationType.Dimex)]
    [InlineData(IdentificationType.CedJur)]
    public void ACostaRicanCustomerWithoutPersonTypeKeepsItsDocument(IdentificationType document)
    {
        var customer = Create(document, null, CostaRican());

        Assert.Equal(document, customer.IdentificationType);
    }

    [Fact]
    public void ANaturalCostaRicanWithCedFisIsAccepted()
    {
        var customer = Create(IdentificationType.CedFis, PersonType.Natural, CostaRican());

        Assert.Equal(PersonType.Natural, customer.PersonType);
    }

    [Fact]
    public void UpdateWithJuridicaAndCcThrowsAndLeavesTheCustomerUntouched()
    {
        var customer = Create(IdentificationType.Nit, PersonType.Natural);
        var version = customer.Version;

        var exception = Fails(() => customer.Update(
            "Otro nombre", null, Identification(IdentificationType.Cc, "1020304050"), PersonType.Juridica,
            Colombian(), Commercial(), "CLI", Now.AddHours(1)));

        Assert.Equal("customers.customer.person_type_requires_nit", exception.Code);
        Assert.Equal("Verde Esencial", customer.Name);
        Assert.Equal(IdentificationType.Nit, customer.IdentificationType);
        Assert.Equal(PersonType.Natural, customer.PersonType);
        Assert.Equal(version, customer.Version);
    }

    [Fact]
    public void UpdateWithNullClearsThePersonType()
    {
        var customer = Create(IdentificationType.Nit, PersonType.Juridica);

        customer.Update(
            "Verde Esencial", null, Identification(IdentificationType.Nit), null,
            Colombian(), Commercial(), "CLI", Now.AddHours(1));

        Assert.Null(customer.PersonType);
    }

    [Fact]
    public void CompletingAnIncompleteCustomerAppliesTheRule()
    {
        var incomplete = Customer.CreateIncomplete(
            CustomerId.New(), TenantId, "Alguien", "3000000001", "CO", "bsuid-1", Now, new FakeNormalizer());

        Fails(() => incomplete.Complete(
            "CLI08000001", "Laura", null, null, Identification(IdentificationType.Cc, "1020304050"),
            PersonType.Juridica, Colombian(), Commercial(), Now.AddHours(1)));

        Assert.False(incomplete.IsComplete);

        incomplete.Complete(
            "CLI08000001", "Laura", null, null, Identification(IdentificationType.Nit),
            PersonType.Juridica, Colombian(), Commercial(), Now.AddHours(1));

        Assert.True(incomplete.IsComplete);
        Assert.Equal(PersonType.Juridica, incomplete.PersonType);
    }

    [Theory]
    [InlineData("Natural", PersonType.Natural)]
    [InlineData("JURIDICA", PersonType.Juridica)]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void ParserReadsTheWireValue(string? wire, PersonType? expected) =>
        Assert.Equal(expected, PersonTypeParser.ParseOptional(wire));

    [Fact]
    public void ParserRejectsAnUnknownValue()
    {
        var exception = Fails(() => PersonTypeParser.ParseOptional("Jurídica"));

        Assert.Equal("customers.customer.person_type_invalid", exception.Code);
    }

    [Fact]
    public void WireValuesHaveNoAccent()
    {
        Assert.Equal("Natural", PersonType.Natural.ToWireValue());
        Assert.Equal("Juridica", PersonType.Juridica.ToWireValue());
    }

    [Theory]
    [InlineData(IdentificationType.CedJur, PersonType.Juridica, "CR", null)]
    [InlineData(IdentificationType.Pasaporte, PersonType.Juridica, "CR", "customers.customer.person_type_requires_ced_jur")]
    [InlineData(IdentificationType.CedJur, PersonType.Natural, "CR", "customers.customer.ced_jur_requires_juridica")]
    [InlineData(IdentificationType.Nif, PersonType.Juridica, "ES", null)]
    [InlineData(IdentificationType.Cc, null, "ES", "customers.customer.document_type_not_allowed")]
    [InlineData(IdentificationType.Nit, PersonType.Juridica, "CO", null)]
    [InlineData(IdentificationType.Cc, PersonType.Juridica, "CO", "customers.customer.person_type_requires_nit")]
    [InlineData(IdentificationType.Cc, null, "CO", null)]
    public void IdentificationRejectionCodeSaysWhyADocumentIsNotAccepted(
        IdentificationType document, PersonType? personType, string country, string? code) =>
        Assert.Equal(code, Customer.IdentificationRejectionCode(document, personType, country));
}
