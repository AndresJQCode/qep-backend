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
        Guid? extensionOf = null,
        string? topUpChoice = null,
        string? topUpReason = null) =>
        new(type, start is null ? null : D(start), end is null ? null : D(end), extensionOf, previousIbc, notes, topUpChoice, topUpReason);

    private static string[] FailedWrite(AbsenceRequest request) => Failed(new AbsenceRequestValidator(), request);

    private static string[] FailedPreview(AbsenceRequest request) => Failed(
        new AbsencePreviewRequestValidator(),
        new AbsencePreviewRequest(request.Type, request.StartDate, request.EndDate, request.ExtensionOf, request.PreviousMonthIbc, request.Notes, TopUpChoice: request.TopUpChoice));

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

    private static string[] Expected(bool fails, string field) => fails ? [field] : [];

    private const string Reason = "Política interna de prueba";

    // Spec 2026-12-14: the choice is a member name of the enum and only an initial general illness admits an explicit one.
    [Theory]
    [InlineData(null, "GeneralIllness", false, null, false)]
    [InlineData("CompanyPolicy", "WorkAccident", true, null, false)]
    [InlineData("CompanyPolicy", "GeneralIllness", false, null, false)]
    [InlineData("FirstTwoDays", "GeneralIllness", false, Reason, false)]
    [InlineData("None", "GeneralIllness", false, Reason, false)]
    [InlineData("Always", "GeneralIllness", false, Reason, true)]
    [InlineData("firstTwoDays", "GeneralIllness", false, Reason, true)]
    [InlineData("FirstTwoDays", "WorkAccident", false, Reason, true)]
    [InlineData("None", "GeneralIllness", true, Reason, true)]
    public void TheChoiceMustBeAKnownNameAndOnlyFitsAnInitialGeneralIllness(
        string? choice, string type, bool extension, string? reason, bool fails)
    {
        var request = Request(type: type, extensionOf: extension ? Guid.NewGuid() : null, topUpChoice: choice, topUpReason: reason);

        Assert.Equal(Expected(fails, "TopUpChoice"), FailedWrite(request));
        Assert.Equal(Expected(fails, "TopUpChoice"), FailedPreview(request));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("   ", true)]
    [InlineData("a\0b", true)]
    [InlineData("201", true)]
    [InlineData("200", false)]
    public void AnExplicitChoiceNeedsAReasonOfAtMost200Characters(string? reason, bool fails)
    {
        reason = reason switch { "201" => new string('a', 201), "200" => new string('a', 200), _ => reason };

        Assert.Equal(Expected(fails, "TopUpReason"), FailedWrite(Request(topUpChoice: "FirstTwoDays", topUpReason: reason)));
        Assert.Empty(FailedWrite(Request(topUpChoice: "CompanyPolicy")));
    }

    [Fact]
    public void TheMessagesNeverRepeatTheReasonNorNameTheType()
    {
        var request = Request(type: "WorkAccident", topUpChoice: "FirstTwoDays", topUpReason: "Motivo reservado de prueba" + new string('a', 201));

        var messages = new AbsenceRequestValidator().Validate(request).Errors.Select(failure => failure.ErrorMessage).ToList();

        Assert.NotEmpty(messages);
        Assert.All(messages, message =>
        {
            Assert.DoesNotContain("Motivo reservado", message, StringComparison.Ordinal);
            Assert.DoesNotContain("incapacidad", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("GeneralIllness", message, StringComparison.Ordinal);
            Assert.DoesNotContain("WorkAccident", message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void PreviewKeepsTheOtherRules()
    {
        Assert.Equal(["PreviousMonthIbc"], FailedPreview(Request(previousIbc: 0)));
        Assert.Equal(["EndDate"], FailedPreview(Request(start: "2026-12-10", end: "2026-12-09")));
    }
}
