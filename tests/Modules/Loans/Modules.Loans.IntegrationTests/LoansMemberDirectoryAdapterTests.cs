using Microsoft.Extensions.DependencyInjection;
using Modules.Loans.Application;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>El adaptador Tenancy → Loans (<c>src/Bootstrapper/LoansMemberDirectory.cs</c>) resuelto del contenedor real.</summary>
public sealed class LoansMemberDirectoryAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: un encargado sin nombre se llama por su correo.
    [Fact]
    public async Task AManagerWithoutNameIsNamedByItsEmail()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var unnamed = await SeedMemberAsync(factory, "sin-nombre@example.com", null, "admin");
        var named = await SeedMemberAsync(factory, "ana@example.com", "Ana Pérez", "admin");
        var tenant = Guid.Parse(TenantId);

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<ILoansMemberDirectory>();
        var found = await directory.FindAsync(tenant, [unnamed, named], Ct);
        var managers = await directory.ListManagersAsync(tenant, Ct);

        Assert.Equal("sin-nombre@example.com", found.Single(member => member.MemberId == unnamed).DisplayName);
        Assert.Equal("Ana Pérez", found.Single(member => member.MemberId == named).DisplayName);
        Assert.Equal("sin-nombre@example.com", managers.Single(member => member.MemberId == unnamed).DisplayName);
        Assert.Equal("Ana Pérez", managers.Single(member => member.MemberId == named).DisplayName);
    }
}
