using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma de los cuerpos de configuración y conceptos. Las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class PayrollRequestValidatorsTests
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

    private static string[] FailedConcept(ConceptRequest request) => Failed(new ConceptRequestValidator(), request);

    [Fact]
    public void AValidConceptOfEachKindPasses()
    {
        Assert.Empty(FailedConcept(new ConceptRequest("Overtime", "Hora extra especial", null, 1.4m)));
        Assert.Empty(FailedConcept(new ConceptRequest("Income", "Auxilio", true, null)));
        Assert.Empty(FailedConcept(new ConceptRequest("Income", "Auxilio sin sugerencia", null, null)));
        Assert.Empty(FailedConcept(new ConceptRequest("Deduction", "Libranza", null, null)));
    }

    [Fact]
    public void AnOvertimeConceptNeedsAMultiplier()
    {
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Overtime", "Hora extra", null, null)));
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Overtime", "Hora extra", null, 0m)));
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Overtime", "Hora extra", null, 10.5m)));
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Overtime", "Hora extra", null, 1.23456m)));
    }

    [Fact]
    public void AMultiplierOnlyForOvertime()
    {
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Income", "Bono", true, 1.5m)));
        Assert.Equal(["Multiplier"], FailedConcept(new ConceptRequest("Deduction", "Libranza", null, 1.5m)));
    }

    [Fact]
    public void ADefaultClassificationOnlyForIncome()
    {
        Assert.Equal(["DefaultSalaryConstitutive"], FailedConcept(new ConceptRequest("Deduction", "Libranza", true, null)));
        Assert.Equal(["DefaultSalaryConstitutive"], FailedConcept(new ConceptRequest("Overtime", "Hora", false, 1.5m)));
    }

    [Theory]
    [InlineData("Overtime", null, 1.5, "Sólo los ingresos pueden ser ocasionales.")]
    [InlineData("Deduction", null, null, "Sólo los ingresos pueden ser ocasionales.")]
    [InlineData("Income", true, null, "Un ingreso ocasional no constituye salario.")]
    [InlineData("Income", null, null, "Un ingreso ocasional no constituye salario.")]
    public void AnOccasionalDefaultNeedsANonSalaryIncome(string kind, bool? constitutive, double? multiplier, string message)
    {
        var request = new ConceptRequest(kind, "Concepto", constitutive, (decimal?)multiplier, true);

        var failure = Assert.Single(
            Assert.Throws<ValidationException>(() => new ConceptRequestValidator().ValidateAndThrow(request)).Errors);

        Assert.Equal("DefaultOccasional", failure.PropertyName);
        Assert.Equal(message, failure.ErrorMessage);
        Assert.Empty(FailedConcept(request with { DefaultOccasional = false }));
        Assert.Empty(FailedConcept(request with { DefaultOccasional = null }));
    }

    [Fact]
    public void ANonSalaryIncomeCanBeOccasionalByDefault() =>
        Assert.Empty(FailedConcept(new ConceptRequest("Income", "Regalo", false, null, true)));

    [Fact]
    public void ANameIsOneToEightyCharacters()
    {
        Assert.Equal(["Name"], FailedConcept(new ConceptRequest("Income", "   ", null, null)));
        Assert.Equal(["Name"], FailedConcept(new ConceptRequest("Income", null, null, null)));
        Assert.Equal(["Name"], FailedConcept(new ConceptRequest("Income", new string('a', 81), null, null)));
        Assert.Empty(FailedConcept(new ConceptRequest("Income", new string('a', 80), null, null)));
    }

    [Fact]
    public void TheKindMustBeAKnownName()
    {
        Assert.Equal(["Kind"], FailedConcept(new ConceptRequest("Ingreso", "Bono", null, null)));
        Assert.Equal(["Kind"], FailedConcept(new ConceptRequest(null, "Bono", null, null)));
    }

    [Fact]
    public void ASettingsBodyNeedsEveryFieldWithKnownNames()
    {
        var validator = new PayrollSettingsRequestValidator();

        Assert.Empty(Failed(validator, new PayrollSettingsRequest("Biweekly", "SalaryOnly", "SalaryOnly", true, false)));
        Assert.Equal(
            ["DualControl", "Exonerated", "OvertimeBase", "TransportCapBase", "TransportFrequency"],
            Failed(validator, new PayrollSettingsRequest("Weekly", "Other", "3", null, null)));
    }

    // Spec 2026-12-13: the setting may be left out (it keeps the saved one); otherwise it travels by the exact name of a member.
    [Theory]
    [InlineData(null, true)]
    [InlineData("None", true)]
    [InlineData("FirstTwoDays", true)]
    [InlineData("AllDays", false)]
    [InlineData("firstTwoDays", false)]
    [InlineData("1", false)]
    public void TheTopUpIsOptionalButMustBeAKnownName(string? topUp, bool valid)
    {
        var failed = Failed(
            new PayrollSettingsRequestValidator(),
            new PayrollSettingsRequest("Biweekly", "SalaryOnly", "SalaryOnly", true, false, topUp));

        string[] expected = valid ? [] : ["GeneralIllnessTopUp"];
        Assert.Equal(expected, failed);
    }

    private static string[] FailedBankFile(BankFileRequest request) => Failed(new BankFileRequestValidator(), request);

    [Fact]
    public void ABankFileRequestNeedsAnApplicationDate() =>
        Assert.Equal(["ApplicationDate"], FailedBankFile(new BankFileRequest("12345678901", null, "A")));

    [Theory]
    [InlineData("A", true)]
    [InlineData("7", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("a", false)]
    [InlineData("AB", false)]
    [InlineData("Ñ", false)]
    public void TheSequenceIsOneUpperLetterOrDigit(string? sequence, bool valid)
    {
        var failed = FailedBankFile(new BankFileRequest("12345678901", new DateOnly(2026, 11, 13), sequence));

        string[] expected = valid ? [] : ["Sequence"];
        Assert.Equal(expected, failed);
    }

    // La cuenta la revisa el handler contra las de la compañía: su error es account_invalid, no validation.failed.
    [Fact]
    public void TheAccountNumberIsNotTheValidatorsJob() =>
        Assert.Empty(FailedBankFile(new BankFileRequest(null, new DateOnly(2026, 11, 13), "A")));
}
