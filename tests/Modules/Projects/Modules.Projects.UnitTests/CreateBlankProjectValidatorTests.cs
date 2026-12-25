using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class CreateBlankProjectValidatorTests
{
    private static readonly Guid Customer = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private readonly CreateBlankProjectValidator _validator = new();

    private static CreateBlankProjectRequest Request(
        string? name = "Mantenimiento del portal", Guid? customerId = null, Guid? memberId = null) =>
        new(name, customerId ?? Customer, memberId ?? Member);

    private List<(string PropertyName, string ErrorMessage)> Errors(CreateBlankProjectRequest request) =>
        _validator.Validate(request).Errors.Select(error => (error.PropertyName, error.ErrorMessage)).ToList();

    [Fact]
    public void AValidRequestPasses() => Assert.Empty(Errors(Request()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ANameThatIsMissingOrBlankFailsOnName(string? name) =>
        Assert.Equal([("Name", "Escribe el nombre del proyecto.")], Errors(Request(name)));

    [Fact]
    public void ANameOf201CharactersFailsOnNameAndOneOf200Passes()
    {
        Assert.Equal(
            [("Name", "El nombre del proyecto admite hasta 200 caracteres.")],
            Errors(Request(new string('a', 201))));
        Assert.Empty(Errors(Request(new string('a', 200))));
        // El tope cuenta el nombre ya recortado, que es el que se guarda.
        Assert.Empty(Errors(Request("  " + new string('a', 200) + "  ")));
    }

    [Fact]
    public void ANameWithANullCharacterFailsOnName() =>
        Assert.Equal([("Name", "El nombre del proyecto tiene un carácter no permitido.")], Errors(Request("Por\0tal")));

    [Fact]
    public void AMissingOrEmptyResponsibleFailsOnResponsibleMemberId()
    {
        Assert.Equal(
            [("ResponsibleMemberId", "Elige el responsable del proyecto.")],
            Errors(new CreateBlankProjectRequest("Mantenimiento", Customer, null)));
        Assert.Equal(
            [("ResponsibleMemberId", "Elige el responsable del proyecto.")],
            Errors(new CreateBlankProjectRequest("Mantenimiento", Customer, Guid.Empty)));
    }

    [Fact]
    public void AMissingCustomerIsNotAValidatorError()
    {
        // El cliente tiene su propio código (customer_required) y lo responde el handler: acá saldría validation.failed.
        Assert.Empty(Errors(new CreateBlankProjectRequest("Mantenimiento", null, Member)));
        Assert.Empty(Errors(new CreateBlankProjectRequest("Mantenimiento", Guid.Empty, Member)));
    }
}
