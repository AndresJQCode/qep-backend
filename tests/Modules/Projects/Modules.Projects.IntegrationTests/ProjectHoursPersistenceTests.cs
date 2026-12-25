using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base suma del consumo de horas (tarjeta 790). Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectHoursPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static async Task LogAsync(QepApiFactory factory, Project project, ProjectStory story, int minutes)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var entry = project.LogTime(story.Id, Walter, new TimeEntryValues(Today, minutes, null), Today, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheScopeSumIsPerProjectAndSkipsWhatIsOutOfScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        // Agregada en un proyecto con cotización: queda fuera del alcance.
        var outOfScope = project.AddStory("Ajuste", null, Guid.CreateVersion7(), Walter, DateTimeOffset.UtcNow);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var other = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Otro proyecto");
        await LogAsync(factory, project, project.Stories[0], 30);
        await LogAsync(factory, project, project.Stories[1], 45);
        await LogAsync(factory, project, outOfScope, 99);
        await LogAsync(factory, other, other.Stories[0], 7);

        await using var scope = factory.Services.CreateAsyncScope();
        var entries = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var ct = TestContext.Current.CancellationToken;
        var sums = await entries.SumInScopeMinutesByProjectAsync(Tenant, [project.Id, other.Id], ct);

        Assert.Equal(2, sums.Count);
        Assert.Equal(75, sums[project.Id]);
        Assert.Equal(7, sums[other.Id]);
        Assert.Empty(await entries.SumInScopeMinutesByProjectAsync(Guid.Parse(OtherTenantId), [project.Id, other.Id], ct));
        Assert.Empty(await entries.SumInScopeMinutesByProjectAsync(Tenant, [], ct));
    }

    private static async Task<int> CountAdvisoryWaitsAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
            WHERE locktype = 'advisory' AND NOT granted
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """,
            connection);
        return (int)(long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task TwoEntriesThatOnlyTogetherCrossNotifyOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var ct = TestContext.Current.CancellationToken;
        // 1920 minutos estimados: el 75 % son 1440.
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);

        // La primera escritura guarda 700, toma el candado y queda abierta.
        await using var first = factory.Services.CreateAsyncScope();
        var firstUnitOfWork = first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await firstUnitOfWork.BeginTransactionAsync(ct);
        first.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(
            project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(Today, 700, null), Today, DateTimeOffset.UtcNow));
        await firstUnitOfWork.SaveChangesAsync(ct);
        await firstUnitOfWork.LockHoursAsync(Tenant, project.Id, ct);

        var second = Task.Run(async () =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(
                project.LogTime(project.Stories[1].Id, Walter, new TimeEntryValues(Today, 740, null), Today, DateTimeOffset.UtcNow));
            await scope.ServiceProvider.GetRequiredService<ProjectHoursWriter>().SaveAsync(Tenant, project.Id, DateTimeOffset.UtcNow, ct);
        }, ct);

        // Espera a que la segunda quede en el candado. Si terminó sin esperar, sigue: la cuenta de eventos lo delata.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!second.IsCompleted && await CountAdvisoryWaitsAsync(factory) == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }

        await transaction.CommitAsync(ct);
        await second;

        var published = Assert.Single(
            await ProjectsWorkerTestSupport.OutboxPayloadsAsync(factory, ProjectsEventNames.HoursThresholdReached));
        Assert.Equal(project.Id, published.GetProperty("projectId").GetGuid());
        Assert.Equal(TenantId, published.GetProperty("tenantId").GetString());
        Assert.Equal("Portal de pacientes", published.GetProperty("projectName").GetString());
        Assert.Equal(project.ResponsibleMemberId, published.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal("AtRisk", published.GetProperty("status").GetString());
        Assert.Equal(1440, published.GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(1920, published.GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal(1, published.GetProperty("notice").GetInt32());
    }

    [Fact]
    public async Task TheHoursLockNeedsATransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => unitOfWork.LockHoursAsync(Tenant, Guid.CreateVersion7(), TestContext.Current.CancellationToken));
    }
}
