using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma del cuerpo de vacaciones: las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class VacationValidatorsTests
{
    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly DateOnly End = new(2027, 1, 5);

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

    private static string[] FailedRequest(VacationRequest request) => Failed(new VacationRequestValidator(), request);

    private static VacationRequest Qep(
        string? origin = "Qep",
        DateOnly? start = null,
        DateOnly? end = null,
        decimal? previousIbc = null,
        int? businessDays = null,
        IReadOnlyList<ExternalVacationMonthRequest>? months = null,
        bool noStart = false,
        bool noEnd = false) =>
        new(origin, noStart ? null : start ?? Start, noEnd ? null : end ?? End, previousIbc, businessDays, months);

    private static VacationRequest External(
        decimal? previousIbc = 2_800_000m, int? businessDays = 9, IReadOnlyList<ExternalVacationMonthRequest>? months = null) =>
        new("External", Start, End, previousIbc, businessDays, months);

    [Fact]
    public void AValidQepRequestPasses() => Assert.Empty(FailedRequest(Qep()));

    [Fact]
    public void AVacationSpansAtMost366Days()
    {
        var start = new DateOnly(2026, 12, 14);
        Assert.Empty(FailedRequest(Qep(start: start, end: start.AddDays(365))));
        Assert.Equal(["EndDate"], FailedRequest(Qep(start: start, end: start.AddDays(366))));
        Assert.Equal(["EndDate"], FailedRequest(Qep(start: new DateOnly(2026, 1, 1), end: DateOnly.MaxValue)));
    }

    [Fact]
    public void AValidExternalRequestPasses() =>
        Assert.Empty(FailedRequest(External(months:
        [
            new ExternalVacationMonthRequest("2026-12", 900_000m, 36_000m, 36_000m, 0m),
            new ExternalVacationMonthRequest("2027-01", null, null, null, null),
        ])));

    [Fact]
    public void TheOriginIsOneOfTheTwoNames()
    {
        Assert.Equal(["Origin"], FailedRequest(Qep(origin: null)));
        Assert.Equal(["Origin"], FailedRequest(Qep(origin: "Qep")));
        Assert.Equal(["Origin"], FailedRequest(Qep(origin: "1")));
    }

    [Fact]
    public void BothDatesAreRequired()
    {
        Assert.Equal(["StartDate"], FailedRequest(Qep(noStart: true)));
        Assert.Equal(["EndDate"], FailedRequest(Qep(noEnd: true)));
    }

    [Fact]
    public void TheEndCannotPrecedeTheStart() =>
        Assert.Equal(["EndDate"], FailedRequest(Qep(start: End, end: Start)));

    [Fact]
    public void AOneDayVacationPasses() => Assert.Empty(FailedRequest(Qep(end: Start)));

    [Fact]
    public void ThePreviousIbcIsPositiveWhenItComes()
    {
        Assert.Equal(["PreviousMonthIbc"], FailedRequest(Qep(previousIbc: 0m)));
        Assert.Equal(["PreviousMonthIbc"], FailedRequest(Qep(previousIbc: -1m)));
        Assert.Empty(FailedRequest(Qep(previousIbc: 2_500_000m)));
    }

    [Fact]
    public void ExternalNeedsThePreviousIbcAndTheBusinessDays()
    {
        Assert.Equal(["PreviousMonthIbc"], FailedRequest(External(previousIbc: null)));
        Assert.Equal(["BusinessDays"], FailedRequest(External(businessDays: null)));
        Assert.Equal(["BusinessDays"], FailedRequest(External(businessDays: 0)));
    }

    [Fact]
    public void QepRejectsBusinessDays()
    {
        Assert.Equal(["BusinessDays"], FailedRequest(Qep(businessDays: 15)));
        Assert.Equal(
            ["ExternalMonths"],
            FailedRequest(Qep(months: [new ExternalVacationMonthRequest("2026-12", null, null, null, null)])));
        Assert.Empty(FailedRequest(Qep(months: [])));
    }

    [Fact]
    public void AMonthHasTheYearMonthShapeAndFallsInsideTheRange()
    {
        Assert.Equal(
            ["ExternalMonths[0].Month"],
            FailedRequest(External(months: [new ExternalVacationMonthRequest("2026-13", null, null, null, null)])));
        Assert.Equal(
            ["ExternalMonths[0].Month"],
            FailedRequest(External(months: [new ExternalVacationMonthRequest(null, null, null, null, null)])));
        Assert.Equal(
            ["ExternalMonths[0].Month"],
            FailedRequest(External(months: [new ExternalVacationMonthRequest("2026-11", null, null, null, null)])));
        Assert.Equal(
            ["ExternalMonths[0].Month"],
            FailedRequest(External(months: [new ExternalVacationMonthRequest("2027-02", null, null, null, null)])));
    }

    [Fact]
    public void AMonthIsNotRepeated() =>
        Assert.Equal(
            ["ExternalMonths[1].Month"],
            FailedRequest(External(months:
            [
                new ExternalVacationMonthRequest("2026-12", null, null, null, null),
                new ExternalVacationMonthRequest("2026-12", null, null, null, null),
            ])));

    [Fact]
    public void TheAmountsOfAMonthAreNotNegative() =>
        Assert.Equal(
            ["ExternalMonths[0].VacationPay", "ExternalMonths[1].HealthAdvance", "ExternalMonths[1].PensionAdvance", "ExternalMonths[1].SolidarityFundAdvance"],
            FailedRequest(External(months:
            [
                new ExternalVacationMonthRequest("2026-12", -1m, 0m, 0m, 0m),
                new ExternalVacationMonthRequest("2027-01", 0m, -1m, -2m, -3m),
            ])));

    private static VacationRequest Compensated(
        string? origin = "Qep",
        DateOnly? end = null,
        decimal? previousIbc = null,
        int? businessDays = null,
        IReadOnlyList<ExternalVacationMonthRequest>? months = null,
        decimal? days = 7.5m) =>
        new(origin, Start, end, previousIbc, businessDays, months, "Compensated", days);

    [Fact]
    public void MissingKindIsEnjoyed()
    {
        // Null or absent is Enjoyed: an old screen keeps sending the same body and nothing changes.
        Assert.Empty(FailedRequest(Qep()));
        Assert.Empty(FailedRequest(Qep() with { Kind = "Enjoyed" }));
        Assert.Equal(["EndDate"], FailedRequest(Qep(noEnd: true)));
        Assert.Equal(["Kind"], FailedRequest(Qep() with { Kind = "Gifted" }));
        Assert.Equal(["CompensatedDays"], FailedRequest(Qep() with { CompensatedDays = 3m }));
    }

    [Fact]
    public void AValidCompensatedRequestPasses() => Assert.Empty(FailedRequest(Compensated()));

    [Fact]
    public void CompensatedRejectsEndDate() => Assert.Equal(["EndDate"], FailedRequest(Compensated(end: Start)));

    [Fact]
    public void CompensatedRequiresDaysWithTwoDecimals()
    {
        Assert.Equal(["CompensatedDays"], FailedRequest(Compensated(days: null)));
        Assert.Equal(["CompensatedDays"], FailedRequest(Compensated(days: 0m)));
        Assert.Equal(["CompensatedDays"], FailedRequest(Compensated(days: 1.555m)));
        Assert.Equal(["CompensatedDays"], FailedRequest(Compensated(days: 360.01m)));
        Assert.Empty(FailedRequest(Compensated(days: 360m)));
        Assert.Empty(FailedRequest(Compensated(days: 0.25m)));
    }

    [Fact]
    public void CompensatedRejectsPreviousMonthIbc()
    {
        Assert.Equal(["PreviousMonthIbc"], FailedRequest(Compensated(previousIbc: 2_000_000m)));
        Assert.Equal(["BusinessDays"], FailedRequest(Compensated(businessDays: 3)));
        Assert.Equal(
            ["ExternalMonths"],
            FailedRequest(Compensated(months: [new ExternalVacationMonthRequest("2026-12", null, null, null, null)])));
    }

    [Fact]
    public void CompensatedOnlyWithQep() => Assert.Equal(["Origin"], FailedRequest(Compensated(origin: "External")));

    [Fact]
    public void ThePreviewNeedsTheOriginAndBothDates()
    {
        var validator = new VacationPreviewRequestValidator();

        Assert.Empty(Failed(validator, new VacationPreviewRequest("External", Start, End)));
        Assert.Equal(["EndDate", "Origin", "StartDate"], Failed(validator, new VacationPreviewRequest(null, null, null)));
        Assert.Equal(["EndDate"], Failed(validator, new VacationPreviewRequest("Qep", End, Start)));
    }
}
