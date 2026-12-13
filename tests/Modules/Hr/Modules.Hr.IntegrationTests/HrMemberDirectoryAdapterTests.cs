using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Hr.IntegrationTests.HrApiHarness;

namespace Modules.Hr.IntegrationTests;

/// <summary>El adaptador Tenancy → Hr (<c>src/Bootstrapper/HrMemberDirectory.cs</c>) resuelto del contenedor real, contra Postgres.</summary>
public sealed class HrMemberDirectoryAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: un miembro sin nombre se llama por su correo.
    [Fact]
    public async Task AMemberWithoutNameIsNamedByItsEmail()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var unnamed = await SeedMemberAsync(factory, "sin-nombre@example.com", null, "advisor");
        var named = await SeedMemberAsync(factory, "ana@example.com", "Ana Pérez", "advisor");
        var tenant = Guid.Parse(HrApiHarness.TenantId);

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IHrMemberDirectory>();
        var subject = (await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships.AsNoTracking()
            .SingleAsync(membership => membership.Id == new MembershipId(unnamed), Ct)).UserId;

        var found = await directory.FindAsync(tenant, [unnamed, named], Ct);
        var active = await directory.ListActiveAsync(tenant, Ct);
        var bySubject = await directory.FindBySubjectAsync(tenant, subject, Ct);

        Assert.Equal("sin-nombre@example.com", found.Single(member => member.MemberId == unnamed).DisplayName);
        Assert.Equal("Ana Pérez", found.Single(member => member.MemberId == named).DisplayName);
        Assert.Equal("sin-nombre@example.com", active.Single(member => member.MemberId == unnamed).DisplayName);
        Assert.Equal("Ana Pérez", active.Single(member => member.MemberId == named).DisplayName);
        Assert.Equal("sin-nombre@example.com", bySubject!.DisplayName);
    }
}
