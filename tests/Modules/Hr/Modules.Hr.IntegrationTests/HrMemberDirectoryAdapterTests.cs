using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Tenancy.Application;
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

    [Fact]
    public async Task FindReportsThePendingStatusOfAnInvitedMembership()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var invited = await SeedInvitedMemberAsync(factory, "invitada@example.com");

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IHrMemberDirectory>();

        var found = Assert.Single(await directory.FindAsync(Guid.Parse(HrApiHarness.TenantId), [invited], Ct));

        Assert.Equal(HrMemberStatus.Pending, found.Status);
        Assert.False(found.IsActive);
    }

    [Fact]
    public async Task FindReportsTheSuspendedStatus()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedMemberAsync(factory, "suspendida@example.com", "Suspendida", "advisor");

        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenantId = new Modules.Tenancy.Domain.TenantId(Guid.Parse(HrApiHarness.TenantId));
        var tenant = await tenancy.Tenants.SingleAsync(candidate => candidate.Id == tenantId, Ct);
        (await tenancy.Memberships.SingleAsync(candidate => candidate.Id == new MembershipId(member), Ct))
            .Suspend(tenant, DateTimeOffset.UtcNow);
        await tenancy.SaveChangesAsync(Ct);
        var directory = scope.ServiceProvider.GetRequiredService<IHrMemberDirectory>();

        var found = Assert.Single(await directory.FindAsync(tenantId.Value, [member], Ct));

        Assert.Equal(HrMemberStatus.Suspended, found.Status);
        Assert.False(found.IsActive);
    }

    [Fact]
    public async Task FindByEmailReturnsTheMembershipOfThatEmailInTheTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var member = await SeedMemberAsync(factory, "ana@example.com", "Ana Pérez", "advisor");

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IHrMemberDirectory>();

        var inTenant = await directory.FindByEmailAsync(Guid.Parse(HrApiHarness.TenantId), "ana@example.com", Ct);
        var inOtherTenant = await directory.FindByEmailAsync(Guid.Parse(OtherTenantId), "ana@example.com", Ct);

        Assert.Equal(member, inTenant!.MemberId);
        Assert.Null(inOtherTenant);
    }

    [Fact]
    public async Task FindByEmailOfAnUnknownEmailIsNull()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IHrMemberDirectory>();

        Assert.Null(await directory.FindByEmailAsync(Guid.Parse(HrApiHarness.TenantId), "nadie@example.com", Ct));
    }

    private static async Task<Guid> SeedInvitedMemberAsync(QepApiFactory factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTimeOffset.UtcNow;

        var user = User.CreateInvited(UserId.New(), email, now);
        identity.Users.Add(user);
        var token = InvitationTokens.Generate();
        var membership = Membership.Invite(
            MembershipId.New(), user.Id.Value, new Modules.Tenancy.Domain.TenantId(Guid.Parse(HrApiHarness.TenantId)),
            "Invitada", ["advisor"], "invitation", token, InvitationTokens.HashOf(token), now,
            Membership.DefaultInvitationTimeToLive);
        tenancy.Memberships.Add(membership);
        await identity.SaveChangesAsync(Ct);
        await tenancy.SaveChangesAsync(Ct);
        return membership.Id.Value;
    }
}
