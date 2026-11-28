using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

// Regla NIT de la parte de facturación (spec 2026-10-26): en Colombia una jurídica se identifica
// con NIT; fuera de Colombia no existe esa distinción. El país que manda es el de la parte (en blanco
// = Colombia), no el del tenant: una jurídica de Costa Rica factura con CED_JUR aunque el tenant sea colombiano.
public sealed class BillingPartyFiscalRulesTests
{
    private static QuotationPartyDetails Billing(PartyPersonType? person, PartyIdentificationType? document, string? country = null) => new()
    {
        Name = "Otra S.A.S.",
        IdentificationNumber = "1020304050",
        PersonType = person,
        IdentificationType = document,
        Country = country,
    };

    [Fact]
    public void AColombianJuridicaWithACcIsRejected()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.Cc, "CO")));

        Assert.Equal("quotations.party.person_type_requires_nit", error.Code);
        Assert.Equal(["Parties.Billing.IdentificationType"], error.FieldErrors.Keys);
    }

    [Fact]
    public void AJuridicaWithoutCountryIsColombianAndNeedsTheNit()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.Cc, "  ")));

        Assert.Equal("quotations.party.person_type_requires_nit", error.Code);
    }

    [Fact]
    public void ALowercaseColombianCountryStillNeedsTheNit()
    {
        Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.Cc, "co")));
    }

    [Fact]
    public void AForeignJuridicaMayBillWithATaxId()
    {
        BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.TaxId, "US"));
    }

    [Theory]
    [InlineData(PartyIdentificationType.CedFis)]
    [InlineData(PartyIdentificationType.Dimex)]
    [InlineData(PartyIdentificationType.Pasaporte)]
    public void ACostaRicanJuridicaWithoutCedJurIsRejected(PartyIdentificationType document)
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, document, "CR")));

        Assert.Equal("quotations.party.person_type_requires_ced_jur", error.Code);
        Assert.Equal(["Parties.Billing.IdentificationType"], error.FieldErrors.Keys);
    }

    [Fact]
    public void ALowercaseCostaRicanJuridicaStillNeedsCedJur()
    {
        Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.CedFis, " cr ")));
    }

    [Fact]
    public void ACostaRicanJuridicaWithCedJurIsValid()
    {
        BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.CedJur, "CR"));
    }

    [Fact]
    public void ANaturalPersonCannotBillWithCedJur()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Natural, PartyIdentificationType.CedJur, "CR")));

        Assert.Equal("quotations.party.ced_jur_requires_juridica", error.Code);
        Assert.Equal(["Parties.Billing.IdentificationType"], error.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(PartyIdentificationType.CedFis)]
    [InlineData(PartyIdentificationType.Dimex)]
    public void ANaturalCostaRicanPartyKeepsItsLocalDocument(PartyIdentificationType document)
    {
        BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Natural, document, "CR"));
    }

    [Theory]
    [InlineData(PartyIdentificationType.CedFis, "CR", true)]
    [InlineData(PartyIdentificationType.Dimex, "CR", true)]
    [InlineData(PartyIdentificationType.CedJur, "CR", true)]
    [InlineData(PartyIdentificationType.TaxId, "CR", false)]
    [InlineData(PartyIdentificationType.CedFis, "CO", false)]
    [InlineData(PartyIdentificationType.CedFis, null, false)]
    public void ThePartyCountryDecidesTheAllowedDocuments(PartyIdentificationType type, string? country, bool expected) =>
        Assert.Equal(expected, type.IsAllowedFor(country));

    [Fact]
    public void AColombianJuridicaWithTheNitIsValid()
    {
        BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, PartyIdentificationType.Nit, "CO"));
    }

    [Fact]
    public void AJuridicaWithoutIdentificationTypeIsNotAConflict()
    {
        BillingPartyFiscalRules.EnsureConsistent(Billing(PartyPersonType.Juridica, null, "CO"));
    }

    [Fact]
    public void NoBillingRowIsNotAConflict()
    {
        BillingPartyFiscalRules.EnsureConsistent(null);
    }
}
