using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas), paso 3: los dos validadores. Los esperados son las
/// claves del contrato (<c>Title</c>, <c>Name</c>…), que <c>ApiExceptionHandler</c> baja a camelCase.</summary>
public sealed class ProjectBoardWritesValidatorTests
{
    private static readonly CreateProjectStoryValidator Story = new();
    private static readonly ProjectEpicWriteValidator Epic = new();

    private static string[] StoryErrors(string? title = "Integración con la pasarela de pagos", Guid? epicId = null, Guid? serviceTypeId = null) =>
        Story.Validate(new CreateProjectStoryRequest(title, epicId, serviceTypeId)).Errors.Select(error => error.PropertyName).Distinct().ToArray();

    private static string[] EpicErrors(string? name) =>
        Epic.Validate(new ProjectEpicWriteRequest(name)).Errors.Select(error => error.PropertyName).Distinct().ToArray();

    [Fact]
    public void AWellFormedStoryIsValid() =>
        Assert.Empty(StoryErrors(epicId: Guid.CreateVersion7(), serviceTypeId: Guid.CreateVersion7()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AStoryTitleThatIsMissingOrBlankIsMarkedOnTitle(string? title) =>
        Assert.Equal(["Title"], StoryErrors(title: title));

    [Fact]
    public void TheStoryTitleAdmitsExactly2000CharactersAfterTrimming()
    {
        Assert.Empty(StoryErrors(title: new string('a', 2000)));
        Assert.Empty(StoryErrors(title: $"  {new string('a', 2000)}  "));
        Assert.Equal(["Title"], StoryErrors(title: new string('a', 2001)));
    }

    [Fact]
    public void TheStoryTitleKeepsTheMessagesOfTheEditValidator()
    {
        Assert.Equal(
            "Escribe el título de la historia.",
            Story.Validate(new CreateProjectStoryRequest("", null, null)).Errors.Single().ErrorMessage);
        Assert.Equal(
            "El título admite hasta 2000 caracteres.",
            Story.Validate(new CreateProjectStoryRequest(new string('a', 2001), null, null)).Errors.Single().ErrorMessage);
    }

    [Fact]
    public void AnEmptyEpicOrServiceTypeIdIsMarkedOnItsField()
    {
        Assert.Equal(["EpicId"], StoryErrors(epicId: Guid.Empty));
        Assert.Equal(["ServiceTypeId"], StoryErrors(serviceTypeId: Guid.Empty));
    }

    [Fact]
    public void AMissingEpicOrServiceTypeIsValid() =>
        Assert.Empty(StoryErrors(epicId: null, serviceTypeId: null));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEpicNameThatIsMissingOrBlankIsMarkedOnName(string? name) =>
        Assert.Equal(["Name"], EpicErrors(name));

    [Fact]
    public void TheEpicNameAdmitsExactly200CharactersAfterTrimming()
    {
        Assert.Empty(EpicErrors(new string('a', 200)));
        Assert.Empty(EpicErrors($"  {new string('a', 200)}  "));
        Assert.Equal(["Name"], EpicErrors(new string('a', 201)));
    }

    [Fact]
    public void TheEpicNameMessagesAreTheContractOnes()
    {
        Assert.Equal("Escribe el nombre de la épica.", Epic.Validate(new ProjectEpicWriteRequest("")).Errors.Single().ErrorMessage);
        Assert.Equal(
            "El nombre de la épica admite hasta 200 caracteres.",
            Epic.Validate(new ProjectEpicWriteRequest(new string('a', 201))).Errors.Single().ErrorMessage);
    }
}
