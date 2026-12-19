using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// La siembra de las pruebas de crear proyectos (spec 2026-12-19): cuatro miembros con roles reales, un cliente, una cotización de
/// proyecto con su plan y su aprobación. Todo es dato inventado y fijo. Quién es elegible se calcula con los roles de la base y no
/// con el stub, así que los miembros se siembran con roles de verdad (calco de <c>QuotationsApiHarness.SeedMemberAsync</c> y
/// <c>SeedCustomRoleAsync</c>).
/// </summary>
internal static class ProjectsQuotationSeed
{
    public sealed record Member(Guid MembershipId, Guid UserId, string Name, string Email);

    /// <summary>«Lina Líder» (admin: líder y quien crea la cotización), «Walter Trabajador» (un rol propio que sólo concede
    /// <c>projects.work</c>), «Ada Asesora» (advisor: ni trabaja ni gestiona) y «Sara Suspendida» (admin, suspendida).</summary>
    public sealed record Members(Member Lead, Member Worker, Member Advisor, Member Suspended);

    public static Task<int> ExecuteSqlAsync(QepApiFactory factory, string sql) =>
        ExecuteAsync(factory, context => context.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken));

    public static async Task<int> ExecuteAsync(QepApiFactory factory, Func<ProjectsDbContext, Task<int>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ProjectsDbContext>());
    }

    public static async Task<Member> SeedMemberAsync(
        QepApiFactory factory, string displayName, string email, string state = "Active", params string[] roles)
    {
        var membershipId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var roleList = string.Join(", ", roles.Select(role => $"'{role}'"));
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO identity.users (id, email, status, created_at, updated_at)
            VALUES ('{userId}', '{email}', 'Active', now(), now())
            """);
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO tenancy.memberships (id, user_id, tenant_id, state, roles, origin, invited_at, accepted_at, expires_at, version, created_at, updated_at, display_name)
            VALUES ('{membershipId}', '{userId}', '{TenantId}', '{state}', ARRAY[{roleList}]::text[], 'invitation', now(), now(), now() + interval '3 days', 1, now(), now(), '{displayName}')
            """);
        return new Member(membershipId, userId, displayName, email);
    }

    /// <summary>Un rol propio del tenant con esos permisos, guardado directo.</summary>
    public static async Task SeedCustomRoleAsync(
        QepApiFactory factory, string key, string displayName, params string[] permissions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IRoleRepository>().Add(
            Modules.Authorization.Domain.Role.Create(
                Modules.Authorization.Domain.RoleId.New(),
                Guid.Parse(TenantId),
                key,
                displayName,
                string.Empty,
                permissions,
                DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<Members> SeedMembersAsync(QepApiFactory factory)
    {
        await SeedCustomRoleAsync(factory, "board_worker", "Trabajador del tablero", Modules.Projects.Application.ProjectsPermissions.Work);
        return new Members(
            await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin"),
            await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "board_worker"),
            await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor"),
            await SeedMemberAsync(factory, "Sara Suspendida", "sara.suspendida@example.com", "Suspended", "admin"));
    }
}
