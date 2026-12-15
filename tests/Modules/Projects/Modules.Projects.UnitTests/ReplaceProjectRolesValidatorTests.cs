using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class ReplaceProjectRolesValidatorTests
{
    private static readonly ReplaceProjectRolesValidator Validator = new();

    private static ProjectRoleRequest Row(
        string? name = "Desarrollador", decimal? rate = 120_000m, bool? archived = false, Guid? id = null) =>
        new(id ?? Guid.CreateVersion7(), name, rate, archived);

    [Fact]
    public void AnEmptyNameMarksItsRowWithTheContractMessage()
    {
        var request = new ReplaceProjectRolesRequest([Row(), Row(name: "  ")]);

        var result = Validator.Validate(request);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Roles[1].Name", error.PropertyName);
        Assert.Equal("Escribe el nombre del rol.", error.ErrorMessage);
    }

    [Fact]
    public void AWellFormedListIsValid()
    {
        var request = new ReplaceProjectRolesRequest([Row(), Row(name: "Diseñador", rate: 90_000.5m, archived: true)]);

        Assert.True(Validator.Validate(request).IsValid);
    }

    public static TheoryData<string, ReplaceProjectRolesRequest, string> RowsOutOfShape => new()
    {
        { "name of 81", new([Row(name: new string('a', 81))]), "Roles[0].Name" },
        { "rate null", new([Row(rate: null)]), "Roles[0].HourlyRate" },
        { "rate negative", new([Row(rate: -1m)]), "Roles[0].HourlyRate" },
        { "rate with three decimals", new([Row(rate: 10.001m)]), "Roles[0].HourlyRate" },
        { "rate above the maximum", new([Row(rate: 1_000_000_000_000m)]), "Roles[0].HourlyRate" },
        { "archived null", new([Row(archived: null)]), "Roles[0].Archived" },
        { "empty id", new([Row(id: Guid.Empty)]), "Roles[0].Id" },
        { "roles null", new(null), "Roles" },
    };

    [Theory]
    [MemberData(nameof(RowsOutOfShape))]
    public void ARowOutOfShapeIsAValidationErrorOnThatRow(string scenario, ReplaceProjectRolesRequest request, string expectedPath)
    {
        var result = Validator.Validate(request);

        Assert.True(result.Errors.Count > 0, scenario);
        Assert.All(result.Errors, error => Assert.Equal(expectedPath, error.PropertyName));
    }
}
