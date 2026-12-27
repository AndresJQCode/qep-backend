using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Phones;

namespace Modules.Customers.UnitTests;

/// <summary>Tarjeta 846: a quién apunta cada fila sin CUC por su teléfono. Pieza pura: se le entregan las filas y los dueños
/// de cada número, sin base. El normalizador es el real porque lo que se prueba incluye los formatos de un mismo teléfono.</summary>
public sealed class ExcelCustomerPhoneMatcherTests
{
    private const string Phone = "+573001234567";

    private static readonly LibPhoneNumberNormalizer Phones = new();

    private static ExcelCustomerRow Row(
        int rowNumber, string? phone, string? type = null, string? number = null, string? cuc = null) =>
        new(rowNumber, cuc, "Ana", null, type, number, phone, null, null, null, null, null, Retefuente: null, VatSurplus: null);

    private static CustomerPhoneOwner Owner(IdentificationType? type = null, string? number = null) =>
        new(CustomerId.New(), type, number);

    private static IReadOnlyDictionary<int, ExcelRowPhoneMatch> Match(
        IReadOnlyList<ExcelCustomerRow> rows, params CustomerPhoneOwner[] owners) =>
        ExcelCustomerPhoneMatcher.Match(
            rows,
            ExcelCustomerPhoneMatcher.PhonesByRow(rows, Phones),
            new Dictionary<string, IReadOnlyList<CustomerPhoneOwner>> { [Phone] = owners });

    [Theory]
    [InlineData("3001234567")]
    [InlineData("300 123 4567")]
    [InlineData("573001234567")]
    [InlineData("+57 (300) 123-4567")]
    public void TheSamePhoneInAnotherFormatPointsToItsOwner(string written)
    {
        var owner = Owner();

        var matches = Match([Row(2, written)], owner);

        Assert.Equal(new ExcelRowPhoneMatch(Phone, owner.Id), matches[2]);
    }

    [Fact]
    public void ARowWithACucOrAnUnreadablePhoneIsNotMatched()
    {
        var matches = Match(
            [Row(2, "3001234567", cuc: "CLI08000001"), Row(3, "123"), Row(4, null), Row(5, "3001234567", cuc: "x")], Owner());

        Assert.Empty(matches);
    }

    [Fact]
    public void APhoneWithTwoOwnersIsAmbiguousEvenWithTheDocumentOfOne()
    {
        var matches = Match(
            [Row(2, "3001234567", "CC", "1010")],
            Owner(IdentificationType.Cc, "1010"), Owner(IdentificationType.Cc, "2020"));

        Assert.True(matches[2].IsAmbiguous);
        Assert.Null(matches[2].TargetId);
    }

    [Theory]
    [InlineData("NIT", "900222222-2", false)]
    [InlineData("CC", "900111111-1", false)]
    [InlineData("NIT", "900111111-1", true)]
    [InlineData(" nit ", "900 111 111 1", true)]
    public void ADifferentDocumentIsAnotherPerson(string type, string number, bool sameCustomer)
    {
        var owner = Owner(IdentificationType.Nit, "900.111.111-1");

        var matches = Match([Row(2, "3001234567", type, number)], owner);

        Assert.Equal(sameCustomer, matches.ContainsKey(2));
    }

    [Fact]
    public void AnOwnerWithoutADocumentIsMatchedAndHalfAPairIsNotADocument()
    {
        var withoutDocument = Owner();
        Assert.Equal(withoutDocument.Id, Match([Row(2, "3001234567", "CC", "1010")], withoutDocument)[2].TargetId);

        var withDocument = Owner(IdentificationType.Cc, "1010");
        var matches = Match([Row(2, "3001234567", type: "NIT"), Row(3, "3001234567", number: "2020")], withDocument);
        Assert.Equal(withDocument.Id, matches[2].TargetId);
        Assert.Equal(withDocument.Id, matches[3].TargetId);
    }

    [Fact]
    public void ASecondDocumentForAnOwnerWithoutOneIsAnotherPerson()
    {
        var owner = Owner();

        var matches = Match([Row(2, "3001234567", "CC", "1010"), Row(3, "3001234567", "CC", "2020")], owner);

        Assert.Equal(owner.Id, matches[2].TargetId);
        Assert.False(matches.ContainsKey(3));
    }
}
