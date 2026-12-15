using FluentValidation.Results;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el 422 trae el campo. Las claves son la ruta CLR del
/// cuerpo; <c>ApiExceptionHandler</c> las baja a camelCase.
/// </summary>
public sealed class ProjectQuotationValidatorsTests
{
    private static readonly Guid Someone = Guid.CreateVersion7();

    private static CreateProjectQuotationRequest Valid() =>
        new(Someone, "Portal de pacientes", "Un portal para agendar citas", Someone, Someone, new DateOnly(2027, 2, 1));

    public static TheoryData<string, string> OutOfShape => new()
    {
        { "emptyName", "Name" },
        { "longName", "Name" },
        { "emptyRequest", "ClientRequest" },
        { "nullLead", "LeadMemberId" },
        { "emptyEstimator", "EstimatorMemberId" },
        { "emptyClient", "ClientId" },
    };

    [Theory]
    [MemberData(nameof(OutOfShape))]
    public async Task AHeaderOutOfShapeIsAValidationErrorOnItsField(string shape, string field)
    {
        var request = shape switch
        {
            "emptyName" => Valid() with { Name = "   " },
            "longName" => Valid() with { Name = new string('a', 201) },
            "emptyRequest" => Valid() with { ClientRequest = string.Empty },
            "nullLead" => Valid() with { LeadMemberId = null },
            "emptyEstimator" => Valid() with { EstimatorMemberId = Guid.Empty },
            "emptyClient" => Valid() with { ClientId = Guid.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new CreateProjectQuotationValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task AValidHeaderPassesAndTheEditDoesNotAskForAClient()
    {
        var create = await new CreateProjectQuotationValidator().ValidateAsync(Valid(), TestContext.Current.CancellationToken);
        var update = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest("A", "B", Someone, Someone, null), TestContext.Current.CancellationToken);
        var edgeName = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest(new string('a', 200), new string('b', 4000), Someone, Someone, null),
            TestContext.Current.CancellationToken);

        Assert.True(create.IsValid, Describe(create));
        Assert.True(update.IsValid, Describe(update));
        Assert.True(edgeName.IsValid, Describe(edgeName));
    }

    [Fact]
    public async Task ARequestOverTheLimitIsAValidationErrorOnItsField()
    {
        var result = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest("A", new string('b', 4001), Someone, Someone, null),
            TestContext.Current.CancellationToken);

        Assert.Equal("ClientRequest", Assert.Single(result.Errors).PropertyName);
    }

    private static CreateProjectTaskRequest ValidTask() =>
        new(Someone, "Estimar alcance y horas", "Dos jornadas con el equipo", Someone, new DateOnly(2027, 1, 20), false);

    public static TheoryData<string, string> TaskOutOfShape => new()
    {
        { "noKey", "ClientRequestId" },
        { "emptyKey", "ClientRequestId" },
        { "emptyTitle", "Title" },
        { "longTitle", "Title" },
        { "longDetail", "Detail" },
        { "noAssignee", "AssigneeMemberId" },
        { "noIsEstimation", "IsEstimation" },
    };

    [Theory]
    [MemberData(nameof(TaskOutOfShape))]
    public async Task ATaskOutOfShapeIsAValidationErrorOnItsField(string shape, string field)
    {
        var request = shape switch
        {
            "noKey" => ValidTask() with { ClientRequestId = null },
            "emptyKey" => ValidTask() with { ClientRequestId = Guid.Empty },
            "emptyTitle" => ValidTask() with { Title = "  " },
            "longTitle" => ValidTask() with { Title = new string('a', 201) },
            "longDetail" => ValidTask() with { Detail = new string('d', 5001) },
            "noAssignee" => ValidTask() with { AssigneeMemberId = null },
            "noIsEstimation" => ValidTask() with { IsEstimation = null },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new CreateProjectTaskValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task ATaskAtTheLimitsPasses()
    {
        var result = await new CreateProjectTaskValidator().ValidateAsync(
            ValidTask() with { Title = new string('a', 200), Detail = new string('d', 5000) },
            TestContext.Current.CancellationToken);
        var withoutDetail = await new CreateProjectTaskValidator().ValidateAsync(
            ValidTask() with { Detail = null, DueOn = null }, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
        Assert.True(withoutDetail.IsValid, Describe(withoutDetail));
    }

    // El alcance de un ítem completo: una fase con un ítem estimado y uno suelto, lo que cada caso de la teoría rompe en un punto.
    private static SaveProjectScopeRequest ValidScope() =>
        new(
            [
                new ProjectPlanPhaseRequest(
                    Guid.CreateVersion7(), "Diseño", false,
                    [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Prototipo", "Detalle", [new(Someone, 4m)])])
            ],
            [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Reunión", null, [new(Someone, 1.5m)])],
            "Supuestos",
            "Exclusiones");

    public static TheoryData<string, string> ScopeOutOfShape => new()
    {
        { "thirtyOnePhases", "Phases" },
        { "threeHundredOneItems", "Items" },
        { "phaseWithoutId", "Phases[0].Id" },
        { "phaseWithoutOptional", "Phases[0].Optional" },
        { "longItemText", "Phases[0].Items[0].Text" },
        { "longItemDetail", "Items[0].Detail" },
        { "zeroHours", "Items[0].Estimates[0].Hours" },
        { "threeDecimalHours", "Items[0].Estimates[0].Hours" },
        { "repeatedRole", "Items[0].Estimates[1].RoleId" },
        { "repeatedRoleInPhase", "Phases[0].Items[0].Estimates[1].RoleId" },
        { "repeatedId", "Items[0].Id" },
        { "longAssumptions", "Assumptions" },
    };

    [Theory]
    [MemberData(nameof(ScopeOutOfShape))]
    public async Task AScopeOutOfShapeIsAValidationErrorOnItsPath(string shape, string path)
    {
        var valid = ValidScope();
        var phaseId = valid.Phases![0]!.Id!.Value;
        var request = shape switch
        {
            "thirtyOnePhases" => valid with
            {
                Phases = [.. Enumerable.Range(0, 31).Select(_ => new ProjectPlanPhaseRequest(Guid.CreateVersion7(), "F", false, []))],
                Items = [],
            },
            "threeHundredOneItems" => valid with
            {
                Phases = [],
                Items = [.. Enumerable.Range(0, 301).Select(_ => new ProjectPlanItemRequest(Guid.CreateVersion7(), "I", null, []))],
            },
            "phaseWithoutId" => valid with { Phases = [valid.Phases[0]! with { Id = null }] },
            "phaseWithoutOptional" => valid with { Phases = [valid.Phases[0]! with { Optional = null }] },
            "longItemText" => valid with
            {
                Phases = [valid.Phases[0]! with { Items = [valid.Phases[0]!.Items![0]! with { Text = new string('a', 2001) }] }],
            },
            "longItemDetail" => valid with { Items = [valid.Items![0]! with { Detail = new string('d', 4001) }] },
            "zeroHours" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 0m)] }] },
            "threeDecimalHours" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 1.005m)] }] },
            "repeatedRole" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 1m), new(Someone, 2m)] }] },
            "repeatedRoleInPhase" => valid with
            {
                Phases = [valid.Phases[0]! with
                {
                    Items = [valid.Phases[0]!.Items![0]! with { Estimates = [new(Someone, 1m), new(Someone, 2m)] }],
                }],
            },
            "repeatedId" => valid with { Items = [valid.Items![0]! with { Id = phaseId }] },
            "longAssumptions" => valid with { Assumptions = new string('s', 4001) },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new ProjectPlanScopeValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(path, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task AnEmptyPhaseNameAndAnEmptyItemTextAreSavedWhileTheEstimatorTypes()
    {
        var valid = ValidScope();
        var request = valid with
        {
            Phases = [valid.Phases![0]! with { Name = string.Empty, Items = [valid.Phases[0]!.Items![0]! with { Text = string.Empty }] }],
        };

        var result = await new ProjectPlanScopeValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
        Assert.True((await new ProjectPlanScopeValidator().ValidateAsync(ValidScope(), TestContext.Current.CancellationToken)).IsValid);
    }

    [Fact]
    public async Task AReturnNoteLongerThan2000IsAValidationError()
    {
        var validator = new ReturnToEstimationValidator();

        var tooLong = await validator.ValidateAsync(
            new ReturnToEstimationRequest(new string('n', 2001)), TestContext.Current.CancellationToken);
        var edge = await validator.ValidateAsync(
            new ReturnToEstimationRequest(new string('n', 2000)), TestContext.Current.CancellationToken);
        var withoutNote = await validator.ValidateAsync(
            new ReturnToEstimationRequest(null), TestContext.Current.CancellationToken);

        Assert.Equal("Note", Assert.Single(tooLong.Errors).PropertyName);
        Assert.True(edge.IsValid, Describe(edge));
        Assert.True(withoutNote.IsValid, Describe(withoutNote));
    }

    private static string Describe(ValidationResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.PropertyName}: {error.ErrorMessage}"));
}
