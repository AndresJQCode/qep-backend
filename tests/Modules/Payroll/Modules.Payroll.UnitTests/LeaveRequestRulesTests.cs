using System.Globalization;
using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

public sealed class LeaveRequestRulesTests
{
    private static readonly Guid CompanyA = Guid.CreateVersion7();
    private static readonly Guid CompanyB = Guid.CreateVersion7();

    private static HrEmploymentSpan Employee(Guid companyId, string start = "2025-06-13", string? endedOn = null) =>
        new(companyId, "Employee", Day(start), endedOn is null ? null : Day(endedOn));

    private static DateOnly Day(string text) => DateOnly.Parse(text, CultureInfo.InvariantCulture);

    private static HrEmployeeContracts With(params HrEmploymentSpan[] contracts) => new(Guid.CreateVersion7(), contracts);

    // Una terminada en A y la vigente en B: Hr sólo permite un contrato activo a la vez.
    private static HrEmployeeContracts InTwoCompanies() =>
        With(Employee(CompanyA, "2024-01-01", "2025-06-12"), Employee(CompanyB));

    private static string[] FailedFields(HrEmployeeContracts employee, Guid? companyId) =>
        Assert.Throws<ValidationException>(() => LeaveRequestRules.ResolveCompany(employee, companyId))
            .Errors.Select(failure => failure.PropertyName).ToArray();

    private static string MessageOf(HrEmployeeContracts employee, Guid? companyId) =>
        Assert.Single(
            Assert.Throws<ValidationException>(() => LeaveRequestRules.ResolveCompany(employee, companyId)).Errors)
            .ErrorMessage;

    [Fact]
    public void WithOneCompanyTheCompanyIsOptional() =>
        Assert.Equal(CompanyA, LeaveRequestRules.ResolveCompany(With(Employee(CompanyA)), null));

    [Fact]
    public void WithContractsInTwoCompaniesTheCompanyIsRequired() =>
        Assert.Equal(["companyId"], FailedFields(InTwoCompanies(), null));

    [Fact]
    public void WithContractsInTwoCompaniesTheChosenOneIsUsed() =>
        Assert.Equal(CompanyB, LeaveRequestRules.ResolveCompany(InTwoCompanies(), CompanyB));

    [Fact]
    public void ACompanyWithoutContractIsRejected() =>
        Assert.Equal(["companyId"], FailedFields(With(Employee(CompanyA)), Guid.CreateVersion7()));

    [Fact]
    public void WithoutAnEmployeeContractThereIsNoCompany()
    {
        var contractor = With(new HrEmploymentSpan(CompanyA, "Contractor", Day("2025-06-13"), null));

        Assert.Equal(["companyId"], FailedFields(contractor, null));
        Assert.Equal(["companyId"], FailedFields(contractor, CompanyA));
    }

    [Fact]
    public void WithContractsInTwoCompaniesTheMessageAsksToChooseAnEmpresa() =>
        Assert.Equal(
            "Tienes contrato con más de una empresa: elige una.",
            MessageOf(InTwoCompanies(), null));

    [Fact]
    public void ACompanyWithoutContractSaysEmpresa() =>
        Assert.Equal(
            "No tienes contrato con esa empresa.",
            MessageOf(With(Employee(CompanyA)), Guid.CreateVersion7()));

    [Fact]
    public void TwoContractsInTheSameCompanyAreOneCompany()
    {
        var employee = With(Employee(CompanyA, "2024-01-01", "2025-06-12"), Employee(CompanyA));

        Assert.Equal(CompanyA, LeaveRequestRules.ResolveCompany(employee, null));
    }

    [Theory]
    [InlineData("22.5", "0", 5, false)]
    [InlineData("7.5", "0", 9, true)]
    [InlineData("10", "5", 5, false)]
    [InlineData("10", "5", 6, true)]
    [InlineData("-2", "0", 1, true)]
    public void ExceedsBalanceComparesAgainstAvailableMinusPending(
        string available, string pending, int days, bool expected) =>
        Assert.Equal(
            expected,
            LeaveRequestRules.ExceedsBalance(
                decimal.Parse(available, CultureInfo.InvariantCulture),
                decimal.Parse(pending, CultureInfo.InvariantCulture),
                days));
}
