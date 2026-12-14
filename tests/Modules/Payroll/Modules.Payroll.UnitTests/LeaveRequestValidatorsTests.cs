using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma del cuerpo de las solicitudes: las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class LeaveRequestValidatorsTests
{
    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly DateOnly End = new(2026, 12, 18);

    private static string[] Failed<T>(AbstractValidator<T> validator, T request)
    {
        try
        {
            validator.ValidateAndThrow(request);
            return [];
        }
        catch (ValidationException exception)
        {
            return exception.Errors.Select(failure => failure.PropertyName).Distinct().Order().ToArray();
        }
    }

    private static LeaveRequestCreateRequest Valid() => new("Vacation", null, Start, End, null);

    private static string[] FailedCreate(LeaveRequestCreateRequest request) =>
        Failed(new LeaveRequestCreateRequestValidator(), request);

    private static string[] FailedPreview(LeaveRequestCreateRequest request) =>
        Failed(
            new LeaveRequestPreviewRequestValidator(),
            new LeaveRequestPreviewRequest(request.Type, request.CompanyId, request.StartDate, request.EndDate));

    [Fact]
    public void AValidRequestPasses()
    {
        Assert.Empty(FailedCreate(Valid()));
        Assert.Empty(FailedCreate(Valid() with { CompanyId = Guid.CreateVersion7(), Notes = "Viaje familiar" }));
        Assert.Empty(FailedCreate(Valid() with { Notes = new string('a', 500) }));
        Assert.Empty(FailedPreview(Valid()));
        Assert.Empty(FailedPreview(Valid() with { CompanyId = Guid.CreateVersion7() }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Illness")]
    [InlineData("vacation")]
    public void TheTypeIsTheExactName(string? type)
    {
        Assert.Equal(["Type"], FailedCreate(Valid() with { Type = type }));
        Assert.Equal(["Type"], FailedPreview(Valid() with { Type = type }));
    }

    [Fact]
    public void BothDatesAreRequired()
    {
        Assert.Equal(["StartDate"], FailedCreate(Valid() with { StartDate = null }));
        Assert.Equal(["EndDate"], FailedCreate(Valid() with { EndDate = null }));
        Assert.Equal(["StartDate"], FailedPreview(Valid() with { StartDate = null }));
        Assert.Equal(["EndDate"], FailedPreview(Valid() with { EndDate = null }));
    }

    [Fact]
    public void TheEndCannotPrecedeTheStartNorSpanMoreThan366Days()
    {
        var backwards = Valid() with { EndDate = Start.AddDays(-1) };
        var tooLong = Valid() with { EndDate = Start.AddDays(366) };

        Assert.Equal(["EndDate"], FailedCreate(backwards));
        Assert.Equal(["EndDate"], FailedCreate(tooLong));
        Assert.Equal(["EndDate"], FailedPreview(backwards));
        Assert.Equal(["EndDate"], FailedPreview(tooLong));
    }

    [Fact]
    public void TheNotesGoUpTo500Characters() =>
        Assert.Equal(["Notes"], FailedCreate(Valid() with { Notes = new string('a', 501) }));

    // PostgreSQL no guarda el carácter nulo: sin esta regla saldría como 500.
    [Fact]
    public void TheNotesRejectTheNullCharacter() =>
        Assert.Equal(["Notes"], FailedCreate(Valid() with { Notes = "a\0b" }));

    private static string[] FailedReject(string? reason) =>
        Failed(new LeaveRequestRejectRequestValidator(), new LeaveRequestRejectRequest(reason));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\0b")]
    public void TheRejectionNeedsAReason(string? reason) =>
        Assert.Equal(["RejectionReason"], FailedReject(reason));

    [Fact]
    public void TheReasonGoesUpTo500Characters() =>
        Assert.Equal(["RejectionReason"], FailedReject(new string('a', 501)));

    [Fact]
    public void AReasonOf500Passes() => Assert.Empty(FailedReject(new string('a', 500)));
}
