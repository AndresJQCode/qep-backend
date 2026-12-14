using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;

namespace Modules.Payroll.IntegrationTests;

/// <summary>El adaptador Tenancy → Payroll (<c>src/Bootstrapper/PayrollMemberDirectory.cs</c>) resuelto del contenedor real.</summary>
public sealed class PayrollMemberDirectoryAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: el actor sin nombre se guarda en la foto con su correo.
    [Fact]
    public async Task FindDisplayNameOfAnActorWithoutNameIsItsEmail()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedMemberAsync(factory, "sin-nombre@example.com", null, "admin");

        await using var scope = factory.Services.CreateAsyncScope();
        var subject = (await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships.AsNoTracking()
            .SingleAsync(membership => membership.Id == new MembershipId(member), Ct)).UserId;
        var directory = scope.ServiceProvider.GetRequiredService<IPayrollMemberDirectory>();

        Assert.Equal("sin-nombre@example.com", await directory.FindDisplayNameAsync(Guid.Parse(PayrollApiHarness.TenantId), subject, Ct));
    }

    [Fact]
    public async Task FindMembershipIdOfTheSubjectIsItsMembership()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedMemberAsync(factory, "empleada@example.com", "Ana Pérez", "admin");

        await using var scope = factory.Services.CreateAsyncScope();
        var subject = (await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships.AsNoTracking()
            .SingleAsync(membership => membership.Id == new MembershipId(member), Ct)).UserId;
        var directory = scope.ServiceProvider.GetRequiredService<IPayrollMemberDirectory>();

        Assert.Equal(member, await directory.FindMembershipIdAsync(Guid.Parse(PayrollApiHarness.TenantId), subject, Ct));
        Assert.Null(await directory.FindMembershipIdAsync(Guid.NewGuid(), subject, Ct));
    }

    [Fact]
    public async Task FindMembershipIdOfAStrangerIsNull()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IPayrollMemberDirectory>();

        Assert.Null(await directory.FindMembershipIdAsync(Guid.Parse(PayrollApiHarness.TenantId), Guid.NewGuid(), Ct));
    }
}
