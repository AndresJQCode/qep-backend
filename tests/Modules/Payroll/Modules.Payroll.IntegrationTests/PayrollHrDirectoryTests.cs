using System.Net.Http.Json;
using BuildingBlocks.Domain.Banking;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain.Engine;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>El adaptador real de <see cref="IPayrollHrDirectory"/> contra Hr y Companies, con los empleados dados de alta por la API de Hr.</summary>
public sealed class PayrollHrDirectoryTests : IClassFixture<PayrollApiFixture>
{
    private static readonly DateOnly Start = new(2026, 11, 1);
    private static readonly DateOnly End = new(2026, 11, 15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollHrDirectoryTests(PayrollApiFixture fixture) => _fixture = fixture;

    private async Task<T> WithDirectoryAsync<T>(Func<IPayrollHrDirectory, Task<T>> action)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IPayrollHrDirectory>());
    }

    [Fact]
    public async Task MapsAnEmployeeHiredThroughHr()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var detail = await HireAsync(tenant, setup, "1020304050");

        var employees = await WithDirectoryAsync(directory =>
            directory.ListEmployeesAsync(tenant.Id, setup.Company.Id, Start, End, Ct));

        var employee = Assert.Single(employees);
        Assert.Equal(EmployeeIdOf(detail), employee.EmployeeId);
        Assert.Equal("Ana", employee.FirstName);
        Assert.Equal("Pérez", employee.LastName);
        Assert.Equal("CC", employee.DocumentType);
        Assert.Equal("1020304050", employee.DocumentNumber);
        Assert.Equal("Standard", employee.ContributorSubtype);
        Assert.False(employee.ForeignPensionExempt);
        Assert.Equal([DayOfWeek.Sunday], employee.RestDays);
        var contract = Assert.Single(employee.Contracts);
        Assert.Equal("Employee", contract.ContractType);
        Assert.Equal("Monthly", contract.SalaryType);
        Assert.Equal(new DateOnly(2026, 1, 15), contract.StartDate);
        Assert.Null(contract.EndedOn);
        var salary = Assert.Single(contract.Salaries);
        Assert.Equal(new HrSalarySource(new DateOnly(2026, 1, 15), 2_500_000m, false), salary);
        var assignment = Assert.Single(contract.Assignments);
        Assert.Equal("Analista", assignment.PositionName);
        Assert.Equal("Principal", assignment.SiteName);
        Assert.Equal("Bodega", assignment.WorkplaceName);
        Assert.Equal(ArlClass.III, assignment.RiskClass);
        Assert.False(assignment.HighRiskPension);
        Assert.Equal("COMFAMA", assignment.CompensationFund);
    }

    [Fact]
    public async Task CarriesTheRestDays()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, HireBody(setup, restDays: ["Saturday", "Sunday"]));

        var employees = await WithDirectoryAsync(directory =>
            directory.ListEmployeesAsync(tenant.Id, setup.Company.Id, Start, End, Ct));

        // Order does not matter to the engine: compare as sets.
        Assert.Equal(
            new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }.Order(),
            Assert.Single(employees).RestDays.Order());
    }

    [Fact]
    public async Task OnlyTheRequestedCompanyContractsCome()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var second = await SeedSecondCompanyAsync(tenant);
        var inFirst = await HireAsync(tenant, HireBody(setup, documentNumber: "1001", firstName: "Ana", lastName: "Alvarez"));
        var inSecond = await HireAsync(tenant, HireBody(
            setup, companyId: second.Company.Id, workplaceId: second.WorkplaceId, documentNumber: "1002", firstName: "Beto", lastName: "Benitez"));

        var first = await WithDirectoryAsync(directory =>
            directory.ListEmployeesAsync(tenant.Id, setup.Company.Id, Start, End, Ct));
        var other = await WithDirectoryAsync(directory =>
            directory.ListEmployeesAsync(tenant.Id, second.Company.Id, Start, End, Ct));

        Assert.Equal([EmployeeIdOf(inFirst)], first.Select(employee => employee.EmployeeId));
        Assert.Equal([EmployeeIdOf(inSecond)], other.Select(employee => employee.EmployeeId));
        Assert.Equal("Norte", Assert.Single(Assert.Single(other).Contracts).Assignments[0].SiteName);
    }

    [Fact]
    public async Task AnotherTenantSeesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, setup);

        var employees = await WithDirectoryAsync(directory =>
            directory.ListEmployeesAsync(Guid.NewGuid(), setup.Company.Id, Start, End, Ct));
        var company = await WithDirectoryAsync(directory =>
            directory.FindCompanyAsync(Guid.NewGuid(), setup.Company.Id, Ct));

        Assert.Empty(employees);
        Assert.Null(company);
    }

    [Fact]
    public async Task ListsThePaymentsOfTheRequestedEmployees()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var body = HireBody(setup, documentNumber: "1001", firstName: "Ana", lastName: "Alvarez");
        body["payment"] = new { paymentMethod = "BankTransfer", bankCode = "1007", bankAccountType = "Savings", bankAccountNumber = "40512345678" };
        var paid = EmployeeIdOf(await HireAsync(tenant, body));
        var unpaid = EmployeeIdOf(await HireAsync(tenant, HireBody(setup, documentNumber: "1002", firstName: "Beto", lastName: "Benitez")));

        var payments = await WithDirectoryAsync(directory => directory.ListPaymentsAsync(tenant.Id, [paid, unpaid], Ct));

        Assert.Equal(2, payments.Count);
        Assert.Equal(
            new HrPaymentSource(paid, "Ana", "Alvarez", "CC", "1001", "BankTransfer", "1007", BankAccountType.Savings, "40512345678"),
            payments.Single(payment => payment.EmployeeId == paid));
        Assert.Equal(
            new HrPaymentSource(unpaid, "Beto", "Benitez", "CC", "1002", null, null, null, null),
            payments.Single(payment => payment.EmployeeId == unpaid));
    }

    [Fact]
    public async Task AnotherTenantSeesNoPayment()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var employee = EmployeeIdOf(await HireAsync(tenant, setup));

        var payments = await WithDirectoryAsync(directory => directory.ListPaymentsAsync(Guid.NewGuid(), [employee], Ct));

        Assert.Empty(payments);
    }

    [Fact]
    public async Task ListEmployeeNamesGivesOnlyThoseOfTheTenant()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        using var other = await NewTenantAsync(_fixture);
        var otherSetup = await SeedSetupAsync(other);
        var ana = EmployeeIdOf(await HireAsync(tenant, HireBody(setup, documentNumber: "1001", firstName: "Ana", lastName: "Alvarez")));
        var beto = EmployeeIdOf(await HireAsync(tenant, HireBody(setup, documentNumber: "1002", firstName: "Beto", lastName: "Benitez")));
        var foreign = EmployeeIdOf(await HireAsync(other, HireBody(otherSetup, documentNumber: "1003")));

        var names = await WithDirectoryAsync(directory => directory.ListEmployeeNamesAsync(tenant.Id, [ana, beto, foreign], Ct));

        Assert.Equal(2, names.Count);
        Assert.Equal(new HrEmployeeName(ana, "Ana", "Alvarez"), names.Single(name => name.EmployeeId == ana));
        Assert.Equal(new HrEmployeeName(beto, "Beto", "Benitez"), names.Single(name => name.EmployeeId == beto));
    }

    [Fact]
    public async Task FindEmployeeContractsListsEveryContractWithItsCompany()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var second = await SeedSecondCompanyAsync(tenant);
        var detail = await HireAsync(tenant, setup);
        var employeeId = EmployeeIdOf(detail);
        var employeeUrl = $"{tenant.HrBase}/employees/{employeeId}";
        var terminated = await tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/contracts/{detail.GetProperty("contract").GetProperty("id").GetGuid()}/terminate",
            new { reason = "Resignation", date = "2026-10-30", notes = (string?)null },
            Ct);
        Assert.True(terminated.IsSuccessStatusCode, await BodyAsync(terminated));
        var reincorporated = await tenant.Payroll.PostAsJsonAsync(
            $"{employeeUrl}/reincorporate",
            HireBody(setup, companyId: second.Company.Id, workplaceId: second.WorkplaceId, startDate: "2026-11-02")["contract"],
            Ct);
        Assert.True(reincorporated.IsSuccessStatusCode, await BodyAsync(reincorporated));

        var found = await WithDirectoryAsync(directory => directory.FindEmployeeContractsAsync(tenant.Id, employeeId, Ct));

        Assert.NotNull(found);
        Assert.Equal(employeeId, found.EmployeeId);
        Assert.Equal(
            [
                new HrEmploymentSpan(setup.Company.Id, "Employee", new DateOnly(2026, 1, 15), new DateOnly(2026, 10, 30)),
                new HrEmploymentSpan(second.Company.Id, "Employee", new DateOnly(2026, 11, 2), null),
            ],
            found.Contracts.OrderBy(span => span.StartDate));
    }

    [Fact]
    public async Task FindEmployeeContractsOfAnotherTenantIsNull()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var employeeId = EmployeeIdOf(await HireAsync(tenant, setup));

        var found = await WithDirectoryAsync(directory => directory.FindEmployeeContractsAsync(Guid.NewGuid(), employeeId, Ct));

        Assert.Null(found);
    }

    [Fact]
    public async Task FindEmployeeContractsByMemberFindsTheLinkedEmployee()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var memberId = await SeedMemberAsync(
            _fixture.Factory, $"empleada-{tenant.IdText[^4..]}@example.com", "Ana Pérez", "admin", tenantId: tenant.IdText);
        var body = HireBody(setup);
        body["memberId"] = memberId;
        var employeeId = EmployeeIdOf(await HireAsync(tenant, body));

        var found = await WithDirectoryAsync(directory => directory.FindEmployeeContractsByMemberAsync(tenant.Id, memberId, Ct));
        var foreign = await WithDirectoryAsync(directory => directory.FindEmployeeContractsByMemberAsync(Guid.NewGuid(), memberId, Ct));

        Assert.NotNull(found);
        Assert.Equal(employeeId, found.EmployeeId);
        Assert.Equal(setup.Company.Id, Assert.Single(found.Contracts).CompanyId);
        Assert.Null(foreign);
    }

    [Fact]
    public async Task FindEmployeeContractsByAnUnlinkedMemberIsNull()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsync(tenant, setup);
        var memberId = await SeedMemberAsync(
            _fixture.Factory, $"sin-ficha-{tenant.IdText[^4..]}@example.com", "Beto Benítez", "admin", tenantId: tenant.IdText);

        var found = await WithDirectoryAsync(directory => directory.FindEmployeeContractsByMemberAsync(tenant.Id, memberId, Ct));

        Assert.Null(found);
    }

    [Fact]
    public async Task ListsOnlyActiveCompanies()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var second = await SeedSecondCompanyAsync(tenant);
        await DeactivateCompanyAsync(tenant.Admin, tenant.Id, second.Company.Id);

        var active = await WithDirectoryAsync(directory => directory.ListActiveCompaniesAsync(tenant.Id, Ct));
        var found = await WithDirectoryAsync(directory => directory.FindCompanyAsync(tenant.Id, second.Company.Id, Ct));

        Assert.Equal([setup.Company.Id], active.Select(company => company.Id));
        Assert.False(found!.IsActive);
        Assert.Equal(second.Company.Name, found.Name);
    }
}
