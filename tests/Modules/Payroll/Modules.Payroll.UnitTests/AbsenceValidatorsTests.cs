using FluentValidation;
using Modules.Payroll.Application;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

/// <summary>Cada fila de la tabla de errores del spec: las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class AbsenceValidatorsTests
{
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

    private static AbsenceRequest Request(
        string? type = "GeneralIllness",
        string? start = "2026-12-06",
        string? end = "2026-12-15",
        decimal? previousIbc = null,
        string? notes = null,
        Guid? extensionOf = null) =>
        new(type, start is null ? null : D(start), end is null ? null : D(end), extensionOf, previousIbc, notes);

    private static string[] FailedWrite(AbsenceRequest request) => Failed(new AbsenceRequestValidator(), request);

    private static string[] FailedPreview(AbsenceRequest request) => Failed(
        new AbsencePreviewRequestValidator(),
        new AbsencePreviewRequest(request.Type, request.StartDate, request.EndDate, request.ExtensionOf, request.PreviousMonthIbc, request.Notes));

    [Fact]
    public void AValidRequestPasses()
    {
        Assert.Empty(FailedWrite(Request()));
        Assert.Empty(FailedWrite(Request(previousIbc: 2_800_000m, notes: "Control médico", extensionOf: Guid.NewGuid())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Unknown")]
    [InlineData("generalillness")]
    [InlineData("0")]
    public void TheTypeMustBeAMemberName(string? type)
    {
        Assert.Equal(["Type"], FailedWrite(Request(type: type)));
        Assert.Equal(["Type"], FailedPreview(Request(type: type)));
    }

    [Theory]
    [InlineData("GeneralIllness")]
    [InlineData("WorkAccident")]
    [InlineData("Maternity")]
    [InlineData("Paternity")]
    [InlineData("PaidLeave")]
    [InlineData("UnpaidLeave")]
    public void EveryTypeIsAccepted(string type) => Assert.Empty(FailedWrite(Request(type: type)));

    [Fact]
    public void BothDatesAreRequired()
    {
        Assert.Equal(["StartDate"], FailedWrite(Request(start: null)));
        Assert.Equal(["EndDate"], FailedWrite(Request(end: null)));
        Assert.Equal(["EndDate", "StartDate"], FailedWrite(Request(start: null, end: null)));
    }

    [Fact]
    public void TheEndCannotBeBeforeTheStart() => Assert.Equal(["EndDate"], FailedWrite(Request(start: "2026-12-10", end: "2026-12-09")));

    [Fact]
    public void AnAbsenceSpansAtMost366Days()
    {
        Assert.Empty(FailedWrite(Request(start: "2026-12-14", end: "2027-12-14")));
        Assert.Equal(["EndDate"], FailedWrite(Request(start: "2026-12-14", end: "2027-12-15")));
        Assert.Equal(["EndDate"], FailedPreview(Request(start: "2026-12-14", end: "9999-12-31")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ThePreviousIbcMustBePositive(int value) => Assert.Equal(["PreviousMonthIbc"], FailedWrite(Request(previousIbc: value)));

    [Fact]
    public void ThePreviousIbcHasAnUpperBoundAndAtMostTwoDecimals()
    {
        // 1e17 does not fit numeric(18,2) (a 500 at the database); three decimals would be rounded silently.
        Assert.Equal(["PreviousMonthIbc"], FailedWrite(Request(previousIbc: 100_000_000_000_000_000m)));
        Assert.Equal(["PreviousMonthIbc"], FailedWrite(Request(previousIbc: InputLimits.MoneyCeiling)));
        Assert.Equal(["PreviousMonthIbc"], FailedWrite(Request(previousIbc: 2_800_000.123m)));
        Assert.Equal(["PreviousMonthIbc"], FailedPreview(Request(previousIbc: 2_800_000.123m)));
        Assert.Empty(FailedWrite(Request(previousIbc: 2_800_000.12m)));
        Assert.Empty(FailedWrite(Request(previousIbc: InputLimits.MoneyCeiling - 0.01m)));
    }

    [Fact]
    public void NotesTopAt500AndRejectNul()
    {
        Assert.Empty(FailedWrite(Request(notes: new string('a', 500))));
        Assert.Equal(["Notes"], FailedWrite(Request(notes: new string('a', 501))));
        Assert.Equal(["Notes"], FailedWrite(Request(notes: "uno\u0000dos")));
    }

    [Fact]
    public void PreviewIgnoresTheNotes()
    {
        Assert.Empty(FailedPreview(Request(notes: new string('a', 501))));
        Assert.Empty(FailedPreview(Request(notes: "uno\u0000dos")));
    }

    [Fact]
    public void PreviewKeepsTheOtherRules()
    {
        Assert.Equal(["PreviousMonthIbc"], FailedPreview(Request(previousIbc: 0)));
        Assert.Equal(["EndDate"], FailedPreview(Request(start: "2026-12-10", end: "2026-12-09")));
    }
}
