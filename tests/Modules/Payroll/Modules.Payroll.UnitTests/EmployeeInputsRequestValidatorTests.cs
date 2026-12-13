using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma del cuerpo de capturas y del de recurrentes. Las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class EmployeeInputsRequestValidatorTests
{
    private static readonly Guid ExtraDay = Guid.Parse("00000000-0000-0000-0001-000000000001");
    private static readonly Guid ExtraNight = Guid.Parse("00000000-0000-0000-0001-000000000002");
    private static readonly Guid Commissions = Guid.Parse("00000000-0000-0000-0002-000000000001");
    private static readonly Guid OtherDeduction = Guid.Parse("00000000-0000-0000-0003-000000000001");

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

    private static string[] FailedInputs(EmployeeInputsRequest request) => Failed(new EmployeeInputsRequestValidator(), request);

    private static EmployeeInputsRequest Inputs(
        OvertimeInputRequest[]? overtime = null, IncomeInputRequest[]? incomes = null, DeductionInputRequest[]? deductions = null) =>
        new(overtime ?? [], incomes ?? [], deductions ?? []);

    [Fact]
    public void AnEmptyRequestPasses() => Assert.Empty(FailedInputs(Inputs()));

    [Fact]
    public void AFullValidRequestPasses() =>
        Assert.Empty(FailedInputs(Inputs(
            [new OvertimeInputRequest(ExtraDay, 4.5m), new OvertimeInputRequest(ExtraNight, 360m)],
            [new IncomeInputRequest(Commissions, 500_000m, true)],
            [new DeductionInputRequest(OtherDeduction, 20_000.5m)])));

    [Fact]
    public void HoursArePositiveWithTwoDecimals()
    {
        Assert.Equal(["Overtime[0].Hours"], FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, 0m)])));
        Assert.Equal(["Overtime[0].Hours"], FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, -1m)])));
        Assert.Equal(["Overtime[0].Hours"], FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, 1.234m)])));
        Assert.Equal(["Overtime[0].Hours"], FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, null)])));
    }

    [Fact]
    public void HoursAtMostThreeHundredSixty()
    {
        Assert.Equal(["Overtime[0].Hours"], FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, 360.01m)])));
        Assert.Empty(FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, 360m)])));
    }

    [Fact]
    public void AmountsArePositiveWithTwoDecimals()
    {
        Assert.Equal(["Incomes[0].Amount"], FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 0m, true)])));
        Assert.Equal(["Incomes[0].Amount"], FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 10.001m, true)])));
        Assert.Equal(
            ["Incomes[0].Amount"],
            FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 10_000_000_000_000_000m, true)])));
        Assert.Equal(["Deductions[1].Amount"], FailedInputs(Inputs(
            deductions: [new DeductionInputRequest(OtherDeduction, 5m), new DeductionInputRequest(OtherDeduction, -5m)])));
    }

    [Fact]
    public void AnOvertimeConceptOnlyOnce() =>
        Assert.Equal(
            ["Overtime[1].ConceptId"],
            FailedInputs(Inputs([new OvertimeInputRequest(ExtraDay, 2m), new OvertimeInputRequest(ExtraDay, 3m)])));

    [Fact]
    public void IncomesNeedTheirClassification() =>
        Assert.Equal(
            ["Incomes[0].SalaryConstitutive"],
            FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, null)])));

    [Fact]
    public void AnOccasionalIncomeIsNeverSalary()
    {
        var both = Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, false), new IncomeInputRequest(Commissions, 1_000m, true, true)]);

        Assert.Equal(["Incomes[1].Occasional"], FailedInputs(both));
        var failure = Assert.Throws<ValidationException>(() => new EmployeeInputsRequestValidator().ValidateAndThrow(both)).Errors.Single();
        Assert.Equal("Un ingreso ocasional no constituye salario.", failure.ErrorMessage);
        Assert.Empty(FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, false, true)])));
        Assert.Empty(FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, true, false)])));
    }

    [Fact]
    public void TheOccasionalMarkDoesNotReplaceTheClassification() =>
        Assert.Equal(
            ["Incomes[0].SalaryConstitutive"],
            FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, null, true)])));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AnyIncomeCanBeAlreadyPaid(bool salaryConstitutive, bool occasional) =>
        Assert.Empty(FailedInputs(Inputs(incomes: [new IncomeInputRequest(Commissions, 1_000m, salaryConstitutive, occasional, true)])));

    [Fact]
    public void EveryLineNeedsItsConcept() =>
        Assert.Equal(
            ["Deductions[0].ConceptId"],
            FailedInputs(Inputs(deductions: [new DeductionInputRequest(Guid.Empty, 1_000m)])));

    [Fact]
    public void ListsHaveTheirLimits()
    {
        Assert.Equal(
            ["Overtime"],
            FailedInputs(Inputs(Enumerable.Range(0, 21).Select(_ => new OvertimeInputRequest(Guid.NewGuid(), 1m)).ToArray())));
        Assert.Equal(
            ["Incomes"],
            FailedInputs(Inputs(incomes: Enumerable.Range(0, 51).Select(_ => new IncomeInputRequest(Commissions, 1m, true)).ToArray())));
        Assert.Equal(
            ["Deductions"],
            FailedInputs(Inputs(deductions: Enumerable.Range(0, 51).Select(_ => new DeductionInputRequest(OtherDeduction, 1m)).ToArray())));
        Assert.Empty(FailedInputs(Inputs(Enumerable.Range(0, 20).Select(_ => new OvertimeInputRequest(Guid.NewGuid(), 1m)).ToArray())));
    }

    [Fact]
    public void ABodyWithoutTheListsFails() =>
        Assert.Equal(["Deductions", "Incomes", "Overtime"], FailedInputs(new EmployeeInputsRequest(null, null, null)));

    private static EmployeeInputsRequest WithNote(string? notes) => new([], [], [], notes);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Horas extras hasta el 8 de noviembre")]
    [InlineData("Primera línea\r\nsegunda línea")]
    public void ANoteThatIsAbsentBlankOrShortPasses(string? notes) => Assert.Empty(FailedInputs(WithNote(notes)));

    [Fact]
    public void TheLimitIs500CharactersAfterTrimming()
    {
        Assert.Empty(FailedInputs(WithNote(new string('a', 500))));
        Assert.Empty(FailedInputs(WithNote($"  {new string('a', 500)}  ")));
        Assert.Empty(FailedInputs(WithNote(string.Concat(Enumerable.Repeat("😀", 500)))));
        Assert.Equal(["Notes"], FailedInputs(WithNote(new string('a', 501))));
        Assert.Equal(["Notes"], FailedInputs(WithNote($"  {new string('a', 501)}")));
        Assert.Equal(["Notes"], FailedInputs(WithNote(string.Concat(Enumerable.Repeat("😀", 501)))));
    }

    [Fact]
    public void ANoteTooLongOrWithTheNullCharacterSaysSoOnItsField()
    {
        static string MessageOf(string notes) => Assert.Single(
            Assert.Throws<ValidationException>(() => new EmployeeInputsRequestValidator().ValidateAndThrow(WithNote(notes))).Errors).ErrorMessage;

        Assert.Equal("La nota no puede pasar de 500 caracteres.", MessageOf(new string('a', 501)));
        Assert.Equal("La nota tiene un carácter no permitido.", MessageOf("Hola\u0000mundo"));
        Assert.Equal("La nota tiene un carácter no permitido.", MessageOf("\u0000"));
        Assert.Equal(["Notes"], FailedInputs(WithNote("Hola\u0000mundo")));
    }

    private static readonly Guid SeverancePayment = Guid.Parse("00000000-0000-0000-0002-000000000026");
    private static readonly Guid SeveranceInterestPayment = Guid.Parse("00000000-0000-0000-0002-000000000027");

    // A social benefit (CST art. 128) is never salary and never occasional: the line it makes is outside every base already.
    [Fact]
    public void ABenefitPaymentIsNeitherSalaryNorOccasional()
    {
        Assert.Empty(FailedInputs(Inputs(incomes:
            [new IncomeInputRequest(SeverancePayment, 1_200_000m, false), new IncomeInputRequest(SeveranceInterestPayment, 144_000m, false)])));
        Assert.Equal(
            ["Incomes[0].SalaryConstitutive", "Incomes[1].Occasional"],
            FailedInputs(Inputs(incomes:
            [
                new IncomeInputRequest(SeverancePayment, 1_200_000m, true),
                new IncomeInputRequest(SeveranceInterestPayment, 144_000m, false, Occasional: true),
            ])));
    }

    [Fact]
    public void ABenefitPaymentIsNotRecurring()
    {
        Assert.Equal(["ConceptId"], FailedRecurring(new RecurringConceptRequest(SeverancePayment, "Fixed", 100m, false, null)));
        Assert.Equal(["ConceptId"], FailedRecurring(new RecurringConceptRequest(SeveranceInterestPayment, "Fixed", 100m, false, null)));
    }

    private static string[] FailedRecurring(RecurringConceptRequest request) =>
        Failed(new RecurringConceptRequestValidator(), request);

    [Fact]
    public void AValidRecurringPasses()
    {
        Assert.Empty(FailedRecurring(new RecurringConceptRequest(Commissions, "Fixed", 100_000m, false, 1_200_000m)));
        Assert.Empty(FailedRecurring(new RecurringConceptRequest(OtherDeduction, "Proportional", 100m, null, null)));
    }

    [Fact]
    public void ARecurringNeedsAKnownModeAnAmountAndACapAtLeastTheAmount()
    {
        Assert.Equal(["Mode"], FailedRecurring(new RecurringConceptRequest(Commissions, "Fijo", 100m, false, null)));
        Assert.Equal(["Amount"], FailedRecurring(new RecurringConceptRequest(Commissions, "Fixed", 0m, false, null)));
        Assert.Equal(["Cap"], FailedRecurring(new RecurringConceptRequest(Commissions, "Fixed", 100m, false, 99m)));
        Assert.Equal(["ConceptId"], FailedRecurring(new RecurringConceptRequest(null, "Fixed", 100m, false, null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("EveryHalf")]
    [InlineData("FirstHalf")]
    [InlineData("SecondHalf")]
    public void AKnownOrAbsentFrequencyPasses(string? frequency) =>
        Assert.Empty(FailedRecurring(new RecurringConceptRequest(Commissions, "Fixed", 100m, false, null, frequency)));

    [Theory]
    [InlineData("")]
    [InlineData("secondHalf")]
    [InlineData("1")]
    [InlineData("Monthly")]
    public void AnUnknownFrequencyFailsOnItsField(string frequency)
    {
        var request = new RecurringConceptRequest(Commissions, "Fixed", 100m, false, null, frequency);

        Assert.Equal(["Frequency"], FailedRecurring(request));
        var failure = Assert.Single(Assert.Throws<ValidationException>(() => new RecurringConceptRequestValidator().ValidateAndThrow(request)).Errors);
        Assert.Equal("Elige una frecuencia válida (EveryHalf, FirstHalf o SecondHalf).", failure.ErrorMessage);
    }
}
