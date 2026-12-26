using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class UpdateProjectValidatorTests
{
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private readonly UpdateProjectValidator _validator = new();

    private static UpdateProjectRequest Request(string? name = "Portal de pacientes 2027") => new(name, Member);

    private List<(string PropertyName, string ErrorMessage)> Errors(UpdateProjectRequest request) =>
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
            Errors(new UpdateProjectRequest("Portal", null)));
        Assert.Equal(
            [("ResponsibleMemberId", "Elige el responsable del proyecto.")],
            Errors(new UpdateProjectRequest("Portal", Guid.Empty)));
    }
}
