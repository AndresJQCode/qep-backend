using System.Text.Json;
using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (detalle, edición y movimiento de historias), paso 3: los dos validadores. Los esperados son las claves del
/// contrato (<c>Title</c>, <c>Criteria[0].Text</c>…), que <c>ApiExceptionHandler</c> baja a camelCase.</summary>
public sealed class ProjectStoryValidatorTests
{
    private static readonly UpdateProjectStoryValidator Update = new();
    private static readonly MoveProjectStoryValidator Move = new();

    private static UpdateProjectStoryRequest Request(
        string? title = "Talleres de descubrimiento",
        string? description = null,
        Guid? assignee = null,
        Guid? epic = null,
        IReadOnlyList<AcceptanceCriterionRequest>? criteria = null,
        bool nullCriteria = false,
        Guid? serviceType = null) =>
        new(title, description, assignee, epic, null, nullCriteria ? null : criteria ?? [], serviceType);

    private static string[] PropertiesOf(UpdateProjectStoryRequest request) =>
        Update.Validate(request).Errors.Select(error => error.PropertyName).Distinct().ToArray();

    [Fact]
    public void AWellFormedBodyIsValid()
    {
        var request = Request(
            description: "Como coordinadora quiero agendar los talleres.",
            assignee: Guid.CreateVersion7(),
            epic: Guid.CreateVersion7(),
            criteria: [new(null, "Agenda enviada al cliente", true), new(Guid.CreateVersion7(), "Acta firmada", false)]);

        Assert.True(Update.Validate(request).IsValid);
    }

    [Fact]
    public void AnEmptyServiceTypeIdIsMarkedOnItsField()
    {
        Assert.Equal(["ServiceTypeId"], PropertiesOf(Request(serviceType: Guid.Empty)));
        Assert.True(Update.Validate(Request(serviceType: null)).IsValid);
        Assert.True(Update.Validate(Request(serviceType: Guid.CreateVersion7())).IsValid);
    }

    [Theory]
    [InlineData("\"2027-03-16\"", true, false)]
    [InlineData("\"15/03/2027\"", true, false)]
    [InlineData("20270315", true, false)]
    [InlineData("true", true, false)]
    [InlineData("\"\\ud800\"", true, false)]
    [InlineData(null, true, true)]
    [InlineData("null", true, true)]
    [InlineData("\"2027-03-15\"", true, true)]
    [InlineData("\"2027-03-16\"", false, true)]
    public void TheStartDateIsMarkedOnItsField(string? startDate, bool withDueDate, bool valid)
    {
        var request = Request() with
        {
            DueDate = withDueDate ? new DateOnly(2027, 3, 15) : null,
            StartDate = startDate is null ? default : JsonDocument.Parse(startDate).RootElement.Clone(),
        };

        Assert.Equal(valid ? [] : ["StartDate"], PropertiesOf(request));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ATitleThatIsMissingOrBlankIsMarkedOnTitle(string? title) =>
        Assert.Equal(["Title"], PropertiesOf(Request(title: title)));

    [Fact]
    public void TheTitleAdmitsExactly2000CharactersAfterTrimming()
    {
        Assert.True(Update.Validate(Request(title: new string('a', 2000))).IsValid);
        Assert.True(Update.Validate(Request(title: $"  {new string('a', 2000)}  ")).IsValid);
        Assert.Equal(["Title"], PropertiesOf(Request(title: new string('a', 2001))));
    }

    [Fact]
    public void TheDescriptionAdmits4000CharactersAndNull()
    {
        Assert.True(Update.Validate(Request(description: null)).IsValid);
        Assert.True(Update.Validate(Request(description: new string('a', 4000))).IsValid);
        Assert.Equal(["Description"], PropertiesOf(Request(description: new string('a', 4001))));
    }

    [Fact]
    public void ACriteriaListThatIsMissingIsMarkedOnCriteria() =>
        Assert.Equal(["Criteria"], PropertiesOf(Request(nullCriteria: true)));

    [Fact]
    public void MoreThan50CriteriaIsMarkedOnCriteria()
    {
        var fifty = Enumerable.Range(0, 50).Select(index => new AcceptanceCriterionRequest(null, $"Criterio {index}", false)).ToList();

        Assert.True(Update.Validate(Request(criteria: fifty)).IsValid);
        Assert.Equal(["Criteria"], PropertiesOf(Request(criteria: [.. fifty, new(null, "Uno de más", false)])));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ACriterionWithoutTextIsMarkedOnItsRow(string? text) =>
        Assert.Equal(["Criteria[1].Text"], PropertiesOf(Request(criteria: [new(null, "Bien", false), new(null, text, false)])));

    [Fact]
    public void ACriterionTextAdmits500Characters()
    {
        Assert.True(Update.Validate(Request(criteria: [new(null, new string('a', 500), false)])).IsValid);
        Assert.Equal(["Criteria[0].Text"], PropertiesOf(Request(criteria: [new(null, new string('a', 501), false)])));
    }

    [Fact]
    public void AnEmptyCriterionIdIsMarkedOnItsRow() =>
        Assert.Equal(["Criteria[0].Id"], PropertiesOf(Request(criteria: [new(Guid.Empty, "Acta firmada", false)])));

    [Fact]
    public void AnEmptyAssigneeOrEpicIdIsMarkedOnItsField()
    {
        Assert.Equal(["AssigneeMemberId"], PropertiesOf(Request(assignee: Guid.Empty)));
        Assert.Equal(["EpicId"], PropertiesOf(Request(epic: Guid.Empty)));
    }

    [Fact]
    public void SeveralFailuresInOneBodyAreAllReported()
    {
        var request = Request(title: "", description: new string('a', 4001), criteria: [new(null, "", false)]);

        Assert.Equal(["Title", "Description", "Criteria[0].Text"], PropertiesOf(request));
    }

    [Theory]
    [InlineData("Done")]
    [InlineData("inreview")]
    [InlineData("ToDo")]
    [InlineData("InProgress")]
    public void AColumnNameIsValidIgnoringCase(string column) =>
        Assert.True(Move.Validate(new MoveProjectStoryRequest(column)).IsValid);

    [Theory]
    [InlineData("Archived")]
    [InlineData("2")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingElseIsMarkedOnColumn(string? column)
    {
        var result = Move.Validate(new MoveProjectStoryRequest(column));

        Assert.Equal(["Column"], result.Errors.Select(error => error.PropertyName).Distinct());
    }
}
