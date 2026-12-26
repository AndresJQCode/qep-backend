using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectPersistenceTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// La sonda de retención de Proyectos: Identity no borra a un usuario huérfano mientras alguna de sus membresías sea responsable de un
/// proyecto o de una historia, o aparezca en la actividad de una historia (como quien actuó, como responsable anterior o como nuevo).
/// Host propio: la sonda lee toda la base, sin tenant. Cada columna se prueba aislada, por SQL, para que una que falte en la sonda no la
/// tape otra.
/// </summary>
public sealed class ProjectsUserReferenceProbeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheResponsibleOfAProjectIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var responsible = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        Assert.False(await RetainsAsync(factory, responsible.UserId));

        await InsertBlankProjectAsync(factory, responsible.MembershipId);

        Assert.True(await RetainsAsync(factory, responsible.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task TheAssigneeOfAStoryIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var assignee = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = NewProject(
            Guid.Parse(TenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(TenantId), "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, project);
        Assert.False(await RetainsAsync(factory, assignee.UserId));

        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.project_stories SET assignee_member_id = '{assignee.MembershipId}' WHERE id = '{project.Stories[0].Id}'");

        Assert.True(await RetainsAsync(factory, assignee.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task WhoActedOnOrWasNamedInTheActivityIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var actor = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "advisor");
        var previous = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var next = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = NewProject(
            Guid.Parse(TenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(TenantId), "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, project);
        var story = project.Stories[0];
        Assert.False(await RetainsAsync(factory, actor.UserId));
        Assert.False(await RetainsAsync(factory, previous.UserId));
        Assert.False(await RetainsAsync(factory, next.UserId));

        await InsertActivityAsync(factory, project.Id, story.Id, 91, $"'{actor.MembershipId}'", "NULL", "NULL");
        Assert.True(await RetainsAsync(factory, actor.UserId));
        Assert.False(await RetainsAsync(factory, previous.UserId));
        Assert.False(await RetainsAsync(factory, next.UserId));

        await InsertActivityAsync(factory, project.Id, story.Id, 92, "NULL", $"'{previous.MembershipId}'", "NULL");
        Assert.True(await RetainsAsync(factory, previous.UserId));
        Assert.False(await RetainsAsync(factory, next.UserId));

        await InsertActivityAsync(factory, project.Id, story.Id, 93, "NULL", "NULL", $"'{next.MembershipId}'");
        Assert.True(await RetainsAsync(factory, next.UserId));
    }

    [Fact]
    public async Task WhoPausedAProjectIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var pauser = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, pauser.UserId));

        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.projects SET status = 'Paused', paused_at = now(), paused_by_member_id = '{pauser.MembershipId}' WHERE id = '{project}'");
        Assert.True(await RetainsAsync(factory, pauser.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));

        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET paused_by_member_id = NULL WHERE id = '{project}'");
        Assert.False(await RetainsAsync(factory, pauser.UserId));
    }

    [Fact]
    public async Task WhoRecordedADeliveryIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var recorder = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = NewProject(
            Guid.Parse(TenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(TenantId), "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, project);
        var epic = project.Epics[0].Id;
        Assert.False(await RetainsAsync(factory, recorder.UserId));

        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.project_epics SET delivery_accepted_on = '2026-12-22', delivery_accepted_by_name = 'Marta Ruiz', delivery_recorded_by_member_id = '{recorder.MembershipId}', delivery_recorded_at = now() WHERE id = '{epic}'");
        Assert.True(await RetainsAsync(factory, recorder.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));

        await ExecuteSqlAsync(factory, $"UPDATE projects.project_epics SET delivery_recorded_by_member_id = NULL WHERE id = '{epic}'");
        Assert.False(await RetainsAsync(factory, recorder.UserId));
    }

    [Fact]
    public async Task WhoSetTheBaselineIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var author = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, author.UserId));

        await ExecuteSqlAsync(
            factory,
            $"UPDATE projects.projects SET baseline_set_at = now(), baseline_set_by_member_id = '{author.MembershipId}' WHERE id = '{project}'");
        Assert.True(await RetainsAsync(factory, author.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));

        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET baseline_set_by_member_id = NULL WHERE id = '{project}'");
        Assert.False(await RetainsAsync(factory, author.UserId));
    }

    [Fact]
    public async Task TheAuthorOfATimeEntryIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var author = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = NewProject(
            Guid.Parse(TenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(TenantId), "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, project);
        Assert.False(await RetainsAsync(factory, author.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, version, created_at, updated_at)
            VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{project.Id}', '{project.Stories[0].Id}', '{author.MembershipId}', '2026-12-19', 30, 'Manual', 1, now(), now())
            """);

        Assert.True(await RetainsAsync(factory, author.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task WhoFinishedAProjectIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var actor = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, actor.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_status_changes (id, tenant_id, project_id, status, actor_member_id, occurred_at)
            VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{project}', 'Cancelled', '{actor.MembershipId}', now())
            """);

        Assert.True(await RetainsAsync(factory, actor.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task TheOwnerOfARunningTimerIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var owner = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = NewProject(
            Guid.Parse(TenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(TenantId), "Verde Esencial S.A.S."));
        await SaveAsync(factory.Services, project);
        Assert.False(await RetainsAsync(factory, owner.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_story_timers (id, tenant_id, project_id, story_id, member_id, started_at)
            VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{project.Id}', '{project.Stories[0].Id}', '{owner.MembershipId}', now())
            """);

        Assert.True(await RetainsAsync(factory, owner.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task SomeoneWhoIsOnlyOnATeamIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, member.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_billing_settings (project_id, tenant_id, version, created_at, updated_at)
            VALUES ('{project}', '{TenantId}', 1, now(), now());
            INSERT INTO projects.project_team_members (project_id, member_id, tenant_id, role_id)
            VALUES ('{project}', '{member.MembershipId}', '{TenantId}', '{Guid.CreateVersion7()}')
            """);

        Assert.True(await RetainsAsync(factory, member.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task WhoMarkedAChargeIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var marker = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, marker.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_charges
                (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, milestone_id, created_by_member_id, version, created_at, updated_at)
            VALUES
                ('{Guid.CreateVersion7()}', '{TenantId}', '{project}', 1, 'Milestone', 'Confirmed', 'Anticipo', 'USD', 4000000, 3000000, 1000000, 570000, '{Guid.CreateVersion7()}', '{marker.MembershipId}', 1, now(), now())
            """);

        Assert.True(await RetainsAsync(factory, marker.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task TheFrozenResponsibleOfAnInvoicedChargeIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var frozen = await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, frozen.UserId));

        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_charges
                (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, milestone_id, invoiced_responsible_member_id, version, created_at, updated_at)
            VALUES
                ('{Guid.CreateVersion7()}', '{TenantId}', '{project}', 1, 'Milestone', 'Invoiced', 'Anticipo', 'USD', 4000000, 3000000, 1000000, 570000, '{Guid.CreateVersion7()}', '{frozen.MembershipId}', 1, now(), now())
            """);

        Assert.True(await RetainsAsync(factory, frozen.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    [Fact]
    public async Task ThePersonOfAFrozenChargeLineIsRetained()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var worker = await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "advisor");
        var bystander = await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor");
        var project = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        Assert.False(await RetainsAsync(factory, worker.UserId));

        var (charge, lines) = ConfirmedCharge(
            Guid.Parse(TenantId), project, 1, worker.MembershipId, await SeedCompanyAsync(factory, Guid.Parse(TenantId)), (Guid.CreateVersion7(), 100m));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            charges.Add(charge);
            charges.AddLines(lines);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        Assert.True(await RetainsAsync(factory, worker.UserId));
        Assert.False(await RetainsAsync(factory, bystander.UserId));
    }

    /// <summary>Una fila de actividad con una sola de las tres columnas de membresía; sólo para la sonda, ya que la API nunca deja una
    /// fila con una única columna.</summary>
    private static Task<int> InsertActivityAsync(
        QepApiFactory factory, Guid projectId, Guid storyId, int ordinal, string actor, string fromMember, string toMember) =>
        ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_story_activities
                (id, tenant_id, project_id, story_id, ordinal, kind, occurred_at, actor_member_id, from_column, to_column, from_member_id, to_member_id)
            VALUES
                ('{Guid.CreateVersion7()}', '{TenantId}', '{projectId}', '{storyId}', {ordinal}, 'Assigned', now(), {actor}, NULL, NULL, {fromMember}, {toMember})
            """);

    private static async Task<bool> RetainsAsync(QepApiFactory factory, Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var probe = scope.ServiceProvider.GetServices<IUserReferenceProbe>().Single(candidate => candidate.Source == "projects");
        return await probe.HasReferencesAsync(userId, Ct);
    }
}
