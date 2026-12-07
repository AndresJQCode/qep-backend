using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-06 §6 A3 contra Postgres: el único del nombre (sin distinguir mayúsculas) traducido por nombre de índice, la
/// cascada de la pertenencia, el token de concurrencia y la lectura agrupada de pertenencias que usa <c>GET /assignees</c>.</summary>
public sealed class TeamPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SaveAsync(QepApiFactory factory, Team team, params Guid[] memberIds)
    {
        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ITeamRepository>();
        repository.Add(team);
        foreach (var memberId in memberIds)
        {
            repository.AddMember(TeamMember.Create(team.Id, memberId, team.TenantId, Now));
        }

        await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task TheNameIndexIgnoresCaseAndIsTranslatedByName()
    {
        await using var lease = await RentAsync();
        using var factory = FactoryFor(lease.Database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        await SaveAsync(factory, Team.Create(tenantId, "Ventas", Now));

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => SaveAsync(factory, Team.Create(tenantId, "ventas", Now)));

        Assert.Equal(MessagingErrorCodes.TeamNameTaken, error.Code);
        Assert.Equal("messaging.team.name_taken", error.Code);
    }

    [Fact]
    public async Task TheSameNameInAnotherTenantIsAllowed()
    {
        await using var lease = await RentAsync();
        using var factory = FactoryFor(lease.Database.GetConnectionString());
        await SaveAsync(factory, Team.Create(Guid.CreateVersion7(), "Ventas", Now));

        await SaveAsync(factory, Team.Create(Guid.CreateVersion7(), "Ventas", Now));
    }

    [Fact]
    public async Task DeletingATeamCascadesItsMembers()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var team = Team.Create(tenantId, "Ventas", Now);
        var other = Team.Create(tenantId, "Soporte", Now);
        var member = Guid.CreateVersion7();
        await SaveAsync(factory, team, member, Guid.CreateVersion7());
        await SaveAsync(factory, other, member);

        using (var scope = factory.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITeamRepository>();
            var loaded = await repository.FindAsync(tenantId, team.Id, Ct);
            Assert.NotNull(loaded);
            repository.Remove(loaded);
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.team_members WHERE team_id = @id", ("id", team.Id)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM messaging.team_members WHERE team_id = @id", ("id", other.Id)));
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        using var factory = FactoryFor(lease.Database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var team = Team.Create(tenantId, "Ventas", Now);
        await SaveAsync(factory, team);

        using var firstScope = factory.Services.CreateScope();
        using var secondScope = factory.Services.CreateScope();
        var first = await firstScope.ServiceProvider.GetRequiredService<ITeamRepository>().FindAsync(tenantId, team.Id, Ct);
        var second = await secondScope.ServiceProvider.GetRequiredService<ITeamRepository>().FindAsync(tenantId, team.Id, Ct);
        Assert.NotNull(first);
        Assert.NotNull(second);
        first.Update("Soporte", Now.AddMinutes(1));
        await firstScope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        second.Update("Cartera", Now.AddMinutes(2));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => secondScope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    /// <summary>Revisión de la rama 2026-12-06: un guardado que agrega personas a un equipo que otro pedido ya borró choca primero con la FK de
    /// <c>team_members</c> (EF inserta antes de actualizar <c>teams</c>), no con el token de versión. Es la misma carrera: 412, no 500.</summary>
    [Fact]
    public async Task AddingMembersToATeamDeletedMeanwhileIsAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        using var factory = FactoryFor(lease.Database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var team = Team.Create(tenantId, "Ventas", Now);
        await SaveAsync(factory, team);

        using var editScope = factory.Services.CreateScope();
        var editRepository = editScope.ServiceProvider.GetRequiredService<ITeamRepository>();
        var edited = await editRepository.FindAsync(tenantId, team.Id, Ct);
        Assert.NotNull(edited);

        using (var deleteScope = factory.Services.CreateScope())
        {
            var deleteRepository = deleteScope.ServiceProvider.GetRequiredService<ITeamRepository>();
            var deleted = await deleteRepository.FindAsync(tenantId, team.Id, Ct);
            Assert.NotNull(deleted);
            deleteRepository.Remove(deleted);
            await deleteScope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        edited.Update("Ventas norte", Now.AddMinutes(1));
        editRepository.AddMember(TeamMember.Create(team.Id, Guid.CreateVersion7(), tenantId, Now.AddMinutes(1)));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => editScope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    [Fact]
    public async Task ListMembershipsReturnsEveryTeamOfEachMemberOnlyForTheTenant()
    {
        await using var lease = await RentAsync();
        using var factory = FactoryFor(lease.Database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var ana = Guid.CreateVersion7();
        var beatriz = Guid.CreateVersion7();
        var sales = Team.Create(tenantId, "Ventas", Now);
        var support = Team.Create(tenantId, "Soporte", Now);
        await SaveAsync(factory, sales, ana, beatriz);
        await SaveAsync(factory, support, ana);
        await SaveAsync(factory, Team.Create(Guid.CreateVersion7(), "Ajeno", Now), ana);

        using var scope = factory.Services.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<ITeamRepository>().ListMembershipsAsync(tenantId, Ct);

        Assert.Equal(3, rows.Count);
        Assert.Contains(new TeamMembershipRow(ana, sales.Id, "Ventas"), rows);
        Assert.Contains(new TeamMembershipRow(ana, support.Id, "Soporte"), rows);
        Assert.Contains(new TeamMembershipRow(beatriz, sales.Id, "Ventas"), rows);
    }
}
