using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class CreateProjectFromQuotationValidatorTests
{
    private static readonly Guid Quotation = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private readonly CreateProjectFromQuotationValidator _validator = new();

    private static CreateProjectFromQuotationRequest Request(
        string? name = "Portal de pacientes", Guid? quotationId = null, Guid? memberId = null) =>
        new(quotationId ?? Quotation, name, memberId ?? Member);

    private IEnumerable<string> ErrorFields(CreateProjectFromQuotationRequest request) =>
        _validator.Validate(request).Errors.Select(error => error.PropertyName);

    [Fact]
    public void AValidRequestPasses() => Assert.Empty(ErrorFields(Request()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ANameThatIsMissingOrBlankFailsOnName(string? name) =>
        Assert.Equal(["Name"], ErrorFields(Request(name)));

    [Fact]
    public void ANameOf201CharactersFailsOnNameAndOneOf200Passes()
    {
        Assert.Equal(["Name"], ErrorFields(Request(new string('a', 201))));
        Assert.Empty(ErrorFields(Request(new string('a', 200))));
        // El tope cuenta el nombre ya recortado, que es el que se guarda.
        Assert.Empty(ErrorFields(Request("  " + new string('a', 200) + "  ")));
    }

    [Fact]
    public void AMissingOrEmptyQuotationFailsOnQuotationId()
    {
        Assert.Equal(["QuotationId"], ErrorFields(new CreateProjectFromQuotationRequest(null, "Portal", Member)));
        Assert.Equal(["QuotationId"], ErrorFields(new CreateProjectFromQuotationRequest(Guid.Empty, "Portal", Member)));
    }

    [Fact]
    public void AMissingOrEmptyResponsibleFailsOnResponsibleMemberId()
    {
        Assert.Equal(["ResponsibleMemberId"], ErrorFields(new CreateProjectFromQuotationRequest(Quotation, "Portal", null)));
        Assert.Equal(["ResponsibleMemberId"], ErrorFields(new CreateProjectFromQuotationRequest(Quotation, "Portal", Guid.Empty)));
    }
}
