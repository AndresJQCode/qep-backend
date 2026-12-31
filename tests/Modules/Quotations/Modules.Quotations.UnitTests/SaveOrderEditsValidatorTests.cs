using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 2026-09-17, «Validación (<c>SaveOrderEditsValidator</c>)». El preview comparte
/// las reglas salvo las de archivos: todavía no se subieron.</summary>
public sealed class SaveOrderEditsValidatorTests
{
    private static readonly Guid ProductId = Guid.CreateVersion7();

    private readonly SaveOrderEditsValidator _save = new();
    private readonly PreviewOrderEditsValidator _preview = new();

    private static SaveOrderEditsCommand Command(
        IReadOnlyList<OrderItemAddition>? items = null,
        OrderEditProofs? proofs = null,
        string? notes = null,
        OrderBillingEditRequest? billing = null) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            3,
            items ?? [new OrderItemAddition(ProductId, 1m)],
            proofs ?? OrderEditProofs.None,
            notes,
            null,
            false,
            Billing: billing);

    private static PreviewOrderEditsQuery Query(OrderEditProofs proofs) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), [new OrderItemAddition(ProductId, 1m)], proofs, null, null, false);

    private static void AssertFailsOn(FluentValidation.Results.ValidationResult result, string propertyName)
    {
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == propertyName);
    }

    // Tarjeta 947: un elemento nulo se marca en su posición; antes reventaba la regla de duplicados (500).
    [Fact]
    public void ANullLineIsRejectedAtItsPosition()
    {
        var command = Command(items: [new OrderItemAddition(ProductId, 1m), null!]);

        var error = Assert.Single(_save.Validate(command).Errors);

        Assert.Equal("Items[1]", error.PropertyName);
    }

    [Fact]
    public void ANullGiftIsRejectedAtItsPosition()
    {
        var command = Command() with { Gifts = [new OrderItemAddition(ProductId, 1m), null!] };

        var error = Assert.Single(_save.Validate(command).Errors);

        Assert.Equal("Gifts[1]", error.PropertyName);
    }

    [Fact]
    public void TwoNullLinesAreNotARepeatedVariant()
    {
        var result = _save.Validate(Command(items: [null!, null!]));

        Assert.Equal(["Items[0]", "Items[1]"], result.Errors.Select(error => error.PropertyName));
    }

    // Spec 2026-11-23: Gifts null conserva los guardados, vacía los quita; una variante una sola vez.
    [Fact]
    public void RejectsTheSameVariantTwiceAsAGift()
    {
        var variantId = Guid.CreateVersion7();
        var command = Command() with { Gifts = [new OrderItemAddition(variantId, 1m), new OrderItemAddition(variantId, 2m)] };

        AssertFailsOn(_save.Validate(command), "Gifts");
    }

    [Fact]
    public void AcceptsNullGifts() => Assert.True(_save.Validate(Command() with { Gifts = null }).IsValid);

    [Fact]
    public void AcceptsAnEmptyGiftList() => Assert.True(_save.Validate(Command() with { Gifts = [] }).IsValid);

    [Fact]
    public void AcceptsAGiftOfAPaidVariant() =>
        Assert.True(_save.Validate(Command() with { Gifts = [new OrderItemAddition(ProductId, 1m)] }).IsValid);

    // Tarjeta 941: el motivo del ajuste, hasta 200 caracteres ya recortado, marcado en su propia posición.
    [Fact]
    public void AReasonOverTwoHundredCharactersPointsAtItsOwnEntry()
    {
        var command = Command() with
        {
            WholesaleReasons = [new(Guid.CreateVersion7(), "Corto"), new(Guid.CreateVersion7(), new string('x', 201))],
        };

        var error = Assert.Single(_save.Validate(command).Errors);

        Assert.Equal("WholesaleReasons[1].Reason", error.PropertyName);
    }

    [Fact]
    public void AReasonIsMeasuredAfterTrimming()
    {
        var command = Command() with
        {
            WholesaleReasons =
            [
                new(Guid.CreateVersion7(), "  " + new string('x', 200) + "  "),
                new(Guid.CreateVersion7(), null),
                new(Guid.CreateVersion7(), string.Empty),
            ],
        };

        Assert.True(_save.Validate(command).IsValid);
    }

    [Fact]
    public void ARepeatedVariantInTheReasonsIsRejected()
    {
        var variantId = Guid.CreateVersion7();
        var command = Command() with { WholesaleReasons = [new(variantId, "Uno"), new(variantId, "Dos")] };

        AssertFailsOn(_save.Validate(command), "WholesaleReasons");
    }

    // Un elemento nulo se saltaba ChildRules y reventaba después (500): es un 422 en su posición.
    [Fact]
    public void ANullReasonEntryIsRejected()
    {
        var command = Command() with { WholesaleReasons = [null!] };

        AssertFailsOn(_save.Validate(command), "WholesaleReasons[0]");
    }

    // PostgreSQL no guarda el NUL en un texto: sin la regla el guardado sale 500.
    [Fact]
    public void AReasonWithANullCharacterPointsAtItsOwnEntry()
    {
        var command = Command() with { WholesaleReasons = [new(Guid.CreateVersion7(), "a\0b")] };

        var error = Assert.Single(_save.Validate(command).Errors);

        Assert.Equal("WholesaleReasons[0].Reason", error.PropertyName);
    }

    [Fact]
    public void ReasonsAreOptional()
    {
        Assert.True(_save.Validate(Command() with { WholesaleReasons = null }).IsValid);
        Assert.True(_save.Validate(Command() with { WholesaleReasons = [] }).IsValid);
    }

    [Fact]
    public void AcceptsACompleteEdit()
    {
        var proofs = new OrderEditProofs(
            [new OrderEditProofAddition(Guid.CreateVersion7(), 150_000m)],
            [new OrderPaymentProofUpdateRequest(Guid.CreateVersion7(), 90_000m, Guid.CreateVersion7())],
            [Guid.CreateVersion7()]);

        var result = _save.Validate(Command(proofs: proofs, notes: "Entregar el lunes"));

        Assert.True(result.IsValid);
    }

    // Spec 2026-10-26: la parte de facturación propia exige número y tipo de documento, como al crear.
    [Fact]
    public void ABillingPartyWithANameRequiresNumberAndIdentificationType()
    {
        var billing = new OrderBillingEditRequest(
            new QuotationPartyRequest("Otra S.A.S.", null, null, null, null, null, null, PersonType: "Juridica"));

        var result = _save.Validate(Command(billing: billing));

        AssertFailsOn(result, "Billing.Party.IdentificationNumber");
        AssertFailsOn(result, "Billing.Party.IdentificationType");
    }

    private static QuotationPartyRequest Party(string type, string? country, string? cityName = null) =>
        new("Otra S.L.", "12345678Z", null, null, null, null, null, IdentificationType: type, Country: country, CityName: cityName);

    [Theory]
    [InlineData("NIF", "ES", "Madrid")]
    [InlineData("NIE", "ES", "Madrid")]
    [InlineData("TAX_ID", "US", "Miami")]
    [InlineData("CC", null, null)]
    public void AnAllowedBillingPairIsAccepted(string type, string? country, string? cityName)
    {
        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(Party(type, country, cityName))));

        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "Billing.Party.IdentificationType");
    }

    [Theory]
    [InlineData("CC", "ES", "Madrid")]
    [InlineData("NIF", null, null)]
    [InlineData("TAX_ID", "CO", null)]
    public void ABillingTypeItsCountryDoesNotAllowIsAFieldError(string type, string? country, string? cityName)
    {
        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(Party(type, country, cityName))));

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationType");
        Assert.Equal("The identification type is not allowed for the country.", error.ErrorMessage);
    }

    [Theory]
    [InlineData("NIT", "ACME SAS")]
    [InlineData("CC", "12A45")]
    public void ALetteredNumberForANumericTypeIsAFieldError(string type, string number)
    {
        var party = Party(type, null) with { IdentificationNumber = number };

        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(party)));

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationNumber");
        Assert.Equal(BuildingBlocks.Domain.Identification.DocumentNumberFormat.NumericTypesMessage, error.ErrorMessage);
    }

    // Review Focus 1: reenviar sin cambios la parte de un pedido con un NIT viejo con letras también se bloquea.
    [Fact]
    public void EditingAnOrderWithAStoredLetteredNitIsRejectedOnTheNumber()
    {
        var party = Party("NIT", null) with { IdentificationNumber = "ACME SAS" };

        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(party)));

        AssertFailsOn(result, "Billing.Party.IdentificationNumber");
    }

    [Fact]
    public void APassportNumberWithLettersIsAccepted()
    {
        var party = Party("PASAPORTE", null) with { IdentificationNumber = "AB123" };

        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(party)));

        Assert.DoesNotContain(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationNumber");
    }

    [Fact]
    public void AMalformedCountryLeavesTheTypeAlone()
    {
        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(Party("NIF", "ESP", "Madrid"))));

        Assert.DoesNotContain(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationType");
    }

    [Fact]
    public void AnUnknownTypeIsOnlyTheKnownCodeError()
    {
        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(Party("XX", "ES", "Madrid"))));

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationType");
        Assert.DoesNotContain("not allowed for the country", error.ErrorMessage);
    }

    [Fact]
    public void AnUnknownBillingTypeNamesTheNewCodes()
    {
        var result = _save.Validate(Command(billing: new OrderBillingEditRequest(Party("XX", null))));

        var error = Assert.Single(result.Errors, e => e.PropertyName == "Billing.Party.IdentificationType");
        Assert.Contains("NIF", error.ErrorMessage);
    }

    [Fact]
    public void AnAbsentBillingIsValid() =>
        Assert.True(_save.Validate(Command(billing: null)).IsValid);

    [Fact]
    public void RejectsAnEmptyItemList() =>
        AssertFailsOn(_save.Validate(Command(items: [])), "Items");

    [Fact]
    public void RejectsARepeatedVariant() =>
        AssertFailsOn(
            _save.Validate(Command(items: [new OrderItemAddition(ProductId, 1m), new OrderItemAddition(ProductId, 2m)])),
            "Items");

    [Fact]
    public void RejectsAnEmptyVariantId() =>
        AssertFailsOn(_save.Validate(Command(items: [new OrderItemAddition(Guid.Empty, 1m)])), "Items[0].VariantId");

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RejectsANonPositiveQuantity(int quantity) =>
        AssertFailsOn(_save.Validate(Command(items: [new OrderItemAddition(ProductId, quantity)])), "Items[0].Quantity");

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void RejectsANewProofWithANonPositiveAmount(int amount) =>
        AssertFailsOn(
            _save.Validate(Command(proofs: new OrderEditProofs(
                [new OrderEditProofAddition(Guid.CreateVersion7(), amount)], [], []))),
            "Proofs.Add[0].Amount");

    // «add[].fileId no vacío (sólo en guardado)».
    [Fact]
    public void RequiresTheFileOfANewProofOnlyWhenSaving()
    {
        var proofs = new OrderEditProofs([new OrderEditProofAddition(null, 150_000m)], [], []);

        AssertFailsOn(_save.Validate(Command(proofs: proofs)), "Proofs.Add[0].FileId");
        Assert.True(_preview.Validate(Query(proofs)).IsValid);
    }

    [Fact]
    public void RejectsAnEmptyFileIdOfANewProofWhenSaving() =>
        AssertFailsOn(
            _save.Validate(Command(proofs: new OrderEditProofs(
                [new OrderEditProofAddition(Guid.Empty, 150_000m)], [], []))),
            "Proofs.Add[0].FileId");

    [Fact]
    public void RejectsUpdatingTheSameProofTwice()
    {
        var proofId = Guid.CreateVersion7();
        var proofs = new OrderEditProofs(
            [],
            [new OrderPaymentProofUpdateRequest(proofId, 1m), new OrderPaymentProofUpdateRequest(proofId, 2m)],
            []);

        AssertFailsOn(_save.Validate(Command(proofs: proofs)), "Proofs.Update");
    }

    [Fact]
    public void RejectsAnEmptyReplacementFile() =>
        AssertFailsOn(
            _save.Validate(Command(proofs: new OrderEditProofs(
                [], [new OrderPaymentProofUpdateRequest(Guid.CreateVersion7(), 1m, Guid.Empty)], []))),
            "Proofs.Update[0].NewFileId");

    [Fact]
    public void RejectsUpdatingAndRemovingTheSameProof()
    {
        var proofId = Guid.CreateVersion7();
        var proofs = new OrderEditProofs([], [new OrderPaymentProofUpdateRequest(proofId, 1m)], [proofId]);

        AssertFailsOn(_save.Validate(Command(proofs: proofs)), "Proofs");
        AssertFailsOn(_preview.Validate(Query(proofs)), "Proofs");
    }

    [Fact]
    public void RejectsTheSameFileAsANewProofAndAsAReplacement()
    {
        var fileId = Guid.CreateVersion7();
        var proofs = new OrderEditProofs(
            [new OrderEditProofAddition(fileId, 1m)],
            [new OrderPaymentProofUpdateRequest(Guid.CreateVersion7(), 1m, fileId)],
            []);

        AssertFailsOn(_save.Validate(Command(proofs: proofs)), "Proofs");
    }

    // Spec 2026-10-17 §5.4: el bloque `shipping` de la edición valida su forma con el campo.
    [Fact]
    public void TheShippingErrorsCarryTheField()
    {
        var shipping = new ShippingRequest(null, "Paid", -1m);

        foreach (var result in new[]
        {
            _save.Validate(Command() with { Shipping = shipping }),
            _preview.Validate(Query(OrderEditProofs.None) with { Shipping = shipping }),
        })
        {
            AssertFailsOn(result, "Shipping.FreightAmount");
            AssertFailsOn(result, "Shipping.FreightChargeMode");
        }
    }

    [Fact]
    public void AcceptsAValidShipping() =>
        Assert.True(_save.Validate(Command() with { Shipping = new ShippingRequest(null, "Charged", 15000m) }).IsValid);

    // Spec 2026-11-27: el país de quien se factura no se asume. Se exige al guardar y no en el cálculo previo.
    [Fact]
    public void ANamedBillingPartyWithoutCountryFailsOnSaveButNotOnPreview()
    {
        var billing = new OrderBillingEditRequest(
            new QuotationPartyRequest("Otra S.A.S.", "900123456", null, null, null, null, null, IdentificationType: "NIT"));

        var saved = _save.Validate(Command(billing: billing));
        var previewed = _preview.Validate(Query(OrderEditProofs.None) with { Billing = billing });

        var error = Assert.Single(saved.Errors, e => e.PropertyName == "Billing.Party.Country");
        Assert.Equal("The country is required when billing to someone else.", error.ErrorMessage);
        Assert.DoesNotContain(previewed.Errors, e => e.PropertyName == "Billing.Party.Country");
    }

    [Fact]
    public void ABillingPartyWithACountryOrForAFinalConsumerHasNoCountryError()
    {
        var withCountry = new OrderBillingEditRequest(
            new QuotationPartyRequest("Otra S.A.S.", "900123456", null, null, null, null, null, IdentificationType: "NIT", Country: "CO"));
        var finalConsumer = new OrderBillingEditRequest(
            new QuotationPartyRequest("Otra S.A.S.", "900123456", null, null, null, null, null, IdentificationType: "NIT"),
            BillsToFinalConsumer: true);

        foreach (var billing in new[] { withCountry, finalConsumer })
        {
            Assert.DoesNotContain(
                _save.Validate(Command(billing: billing)).Errors, e => e.PropertyName == "Billing.Party.Country");
        }
    }
}
