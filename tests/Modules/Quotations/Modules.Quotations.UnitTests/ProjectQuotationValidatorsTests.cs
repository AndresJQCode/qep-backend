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

    private static string Describe(ValidationResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.PropertyName}: {error.ErrorMessage}"));
}
