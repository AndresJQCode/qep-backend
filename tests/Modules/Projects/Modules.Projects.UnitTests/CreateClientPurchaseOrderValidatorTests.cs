using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El validador de <c>POST …/purchase-orders</c> (tarjeta 664): da el campo; el dominio, el código.</summary>
public sealed class CreateClientPurchaseOrderValidatorTests
{
    private static readonly CreateClientPurchaseOrderValidator Validator = new();

    private static CreateClientPurchaseOrderRequest Request(
        string? number = "OC-1",
        DateOnly? issuedOn = null,
        bool withoutDate = false,
        decimal? amount = 10m,
        IReadOnlyList<Guid>? milestones = null,
        IReadOnlyList<Guid>? charges = null,
        string? note = null) =>
        new(number, withoutDate ? null : issuedOn ?? new DateOnly(2026, 12, 1), amount, milestones, charges, note, Guid.CreateVersion7());

    private static string[] Fields(CreateClientPurchaseOrderRequest request) =>
        [.. Validator.Validate(request).Errors.Select(error => error.PropertyName.Split('[')[0]).Distinct()];

    public static TheoryData<string?> BadNumbers => new(null, "   ", new string('1', 61), "OC\0");

    [Theory]
    [MemberData(nameof(BadNumbers))]
    public void TheNumberIsRequiredShortAndWithoutNullCharacters(string? number) => Assert.Equal(["Number"], Fields(Request(number)));

    [Fact]
    public void TheDateIsRequired() => Assert.Equal(["IssuedOn"], Fields(Request(withoutDate: true)));

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10.005")]
    public void TheAmountIsPositiveWithTwoDecimals(string amount) =>
        Assert.Equal(["Amount"], Fields(Request(amount: decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture))));

    [Fact]
    public void TheNoteHasAtMostFiveHundredCharacters() => Assert.Equal(["Note"], Fields(Request(note: new string('a', 501))));

    [Fact]
    public void TheListsDoNotAcceptAnEmptyId()
    {
        Assert.Equal(["MilestoneIds"], Fields(Request(milestones: [Guid.Empty])));
        Assert.Equal(["ChargeIds"], Fields(Request(charges: [Guid.Empty])));
    }

    [Fact]
    public void WithoutAmountAndWithoutListsItPasses() => Assert.Empty(Fields(Request(amount: null)));
}
