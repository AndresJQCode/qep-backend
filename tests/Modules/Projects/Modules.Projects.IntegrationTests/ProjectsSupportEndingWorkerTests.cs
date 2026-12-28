using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;
using static Modules.Projects.IntegrationTests.ProjectsWorkerTestSupport;
using QuotationBillingMode = Modules.Quotations.Domain.ProjectBillingMode;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// El barrido del plazo de soporte que vence (tarjeta 806), de punta a punta contra Postgres. El host tiene los workers apagados: la prueba arma
/// el worker y llama a <c>RunOnceAsync</c> con el instante que quiere. Los proyectos se cierran por HTTP el 2026-01-15 con 30 días de soporte: el
/// plazo termina el 2026-02-14, ya pasado para el reloj real, así que el cierre no avisa y el aviso queda para el barrido. La empresa sembrada
/// está en America/Bogota (UTC-5, sin horario de verano): los siete días empiezan el 2026-02-07 a las 05:00Z.
/// </summary>
public sealed class ProjectsSupportEndingWorkerTests
{
    private const string SupportEvent = "projects.support.ending.v1";

    private const string ClosedOn = "2026-01-15";

    private const string EndsOn = "2026-02-14";

    private static readonly DateTimeOffset WithinTheWindow = new(2026, 2, 10, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<int> RunAsync(QepApiFactory factory, DateTimeOffset now) =>
        ActivatorUtilities.CreateInstance<ProjectsSupportEndingWorker>(factory.Services).RunOnceAsync(now, Ct);

    private static Task<IReadOnlyList<JsonElement>> EventsAsync(QepApiFactory factory) => OutboxPayloadsAsync(factory, SupportEvent);

    private static Task<Setup> SetUpAsync(QepApiFactory factory, int supportDays = 30) =>
        SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed, supportDays: supportDays);

    // Las historias se dan por hechas por SQL, sin mover la versión del proyecto, que es la que viaja en If-Match.
    private static async Task CloseAsync(QepApiFactory factory, Setup setup, Guid projectId, string closedOn = ClosedOn)
    {
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET \"column\" = 'Done' WHERE project_id = '{projectId}'");
        var version = await BoardVersionAsync(factory, projectId);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        using var closed = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/close", new { closedOn, note = (string?)null },
            ifMatch: $"\"{version}\"");
        Assert.True(closed.StatusCode == HttpStatusCode.OK, await BodyAsync(closed));
    }

    private static async Task ReopenAsync(QepApiFactory factory, Setup setup, Guid projectId)
    {
        var version = await BoardVersionAsync(factory, projectId);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        using var reopened = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/reopen", ifMatch: $"\"{version}\"");
        Assert.True(reopened.StatusCode == HttpStatusCode.OK, await BodyAsync(reopened));
    }

    private static async Task<long> CountMarksAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM projects.project_support_notices", connection);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    // Las dos réplicas quedan retenidas en la fila del proyecto, cada una con su página ya leída y sin marca, hasta que las dos esperan: así lo
    // único que las separa es la marca. Sin ella saldrían dos eventos (CA-1).
    [Fact]
    public async Task TwoReplicasAtOnceLeaveOneNotice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);

        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(Ct);
        var holding = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand(
            "SELECT 1 FROM projects.projects WHERE id = @project FOR NO KEY UPDATE", holder, holding))
        {
            hold.Parameters.AddWithValue("project", projectId);
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var replicas = new[] { new CapturingLogger<ProjectsSupportEndingWorker>(), new CapturingLogger<ProjectsSupportEndingWorker>() };
        var runs = replicas
            .Select(logger => Task.Run(
                () => ActivatorUtilities.CreateInstance<ProjectsSupportEndingWorker>(factory.Services, logger)
                    .RunOnceAsync(WithinTheWindow, Ct),
                Ct))
            .ToList();

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (await CountWaitingForTheProjectAsync(connectionString) < 2)
        {
            if (DateTime.UtcNow > deadline)
            {
                await holding.RollbackAsync(Ct);
                Assert.Fail("The two replicas never both waited for the project row.");
            }

            await Task.Delay(100, Ct);
        }

        await holding.CommitAsync(Ct);
        var told = await Task.WhenAll(runs);

        Assert.Equal(1, told.Sum());
        Assert.Empty(replicas.SelectMany(logger => logger.Errors));
        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, await CountMarksAsync(factory));
    }

    private static async Task<long> CountWaitingForTheProjectAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' " +
            "AND query LIKE '%FROM projects.projects%' AND query LIKE '%FOR SHARE%'",
            connection);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task TheNoticeGoesOutSevenDaysBeforeInTheCompanyZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Empty(await EventsAsync(factory));

        // A las 04:59Z del 7 de febrero todavía es 6 en Bogotá: faltan ocho días.
        Assert.Equal(0, await RunAsync(factory, new DateTimeOffset(2026, 2, 7, 4, 59, 0, TimeSpan.Zero)));
        Assert.Empty(await EventsAsync(factory));

        Assert.Equal(1, await RunAsync(factory, new DateTimeOffset(2026, 2, 7, 5, 0, 0, TimeSpan.Zero)));

        var notice = Assert.Single(await EventsAsync(factory));
        Assert.Equal(Guid.Parse(TenantId), notice.GetProperty("tenantId").GetGuid());
        Assert.Equal(projectId, notice.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", notice.GetProperty("projectName").GetString());
        Assert.Equal(setup.Members.Worker.MembershipId, notice.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal(EndsOn, notice.GetProperty("endsOn").GetString());
    }

    [Fact]
    public async Task RepeatingTheRunAddsNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);

        Assert.Equal(1, await RunAsync(factory, WithinTheWindow));
        Assert.Equal(0, await RunAsync(factory, WithinTheWindow.AddMinutes(15)));

        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, await CountMarksAsync(factory));
    }

    [Fact]
    public async Task ATermAlreadyOverIsNotNotified()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);

        // Las 05:00Z del 15 de febrero son la medianoche siguiente al último día del plazo.
        Assert.Equal(0, await RunAsync(factory, new DateTimeOffset(2026, 2, 15, 5, 0, 0, TimeSpan.Zero)));

        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, await CountMarksAsync(factory));
    }

    [Fact]
    public async Task ReopeningAndClosingAgainNotifiesAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Equal(1, await RunAsync(factory, WithinTheWindow));

        await ReopenAsync(factory, setup, projectId);
        Assert.Equal(0, await RunAsync(factory, WithinTheWindow));

        await CloseAsync(factory, setup, projectId);
        Assert.Equal(1, await RunAsync(factory, WithinTheWindow));

        var notices = await EventsAsync(factory);
        Assert.Equal(2, notices.Count);
        Assert.Equal(2, notices.Select(notice => notice.GetProperty("closingId").GetGuid()).Distinct().Count());
        Assert.All(notices, notice => Assert.Equal(EndsOn, notice.GetProperty("endsOn").GetString()));
    }

    // Lo que el feed devuelve para ese día: es de donde el barrido saca qué planes leer.
    private static async Task<IReadOnlyList<Guid>> PendingAsync(QepApiFactory factory, string day)
    {
        using var scope = factory.Services.CreateScope();
        var feed = scope.ServiceProvider.GetRequiredService<IProjectSupportFeed>();
        var today = DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var page = await feed.ListProjectsAsync(Guid.Parse(TenantId), today, null, 100, Ct);
        return page.Select(project => project.Id).ToList();
    }

    // Las 15:00Z son las 10:00 en Bogotá: a esa hora el día es el mismo en los dos.
    private static DateTimeOffset DuringTheDayOf(string day) =>
        new(DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), new TimeOnly(15, 0), TimeSpan.Zero);

    [Theory]
    [InlineData(0, "2026-02-10")] // Sin días de soporte.
    [InlineData(30, "2026-02-15")] // El plazo ya venció.
    [InlineData(30, "2026-01-20")] // La ventana no ha empezado.
    public async Task AClosingThatCannotNotifyTodayIsNotReadAgain(int supportDays, string day)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory, supportDays);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Equal([projectId], await PendingAsync(factory, day));

        Assert.Equal(0, await RunAsync(factory, DuringTheDayOf(day)));

        Assert.Empty(await PendingAsync(factory, day));
        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, await CountMarksAsync(factory));
    }

    [Fact]
    public async Task AClosingReadEarlyStillNotifiesAfterDaysOff()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Equal(0, await RunAsync(factory, DuringTheDayOf("2026-01-20")));

        // La siguiente corrida es la del último día del plazo.
        Assert.Equal(1, await RunAsync(factory, DuringTheDayOf(EndsOn)));

        Assert.Single(await EventsAsync(factory));
    }

    [Fact]
    public async Task AnEndedTermIsReadAgainIfTheCompanyDayGoesBack()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Equal(0, await RunAsync(factory, DuringTheDayOf("2026-02-15")));
        Assert.Empty(await PendingAsync(factory, "2026-02-15"));

        Assert.Equal([projectId], await PendingAsync(factory, EndsOn));
    }

    [Fact]
    public async Task ClosingAgainAfterAnEndedTermNotifies()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Assert.Equal(0, await RunAsync(factory, DuringTheDayOf("2026-02-15")));

        await ReopenAsync(factory, setup, projectId);
        await CloseAsync(factory, setup, projectId, "2026-01-20");
        Assert.Equal(1, await RunAsync(factory, DuringTheDayOf("2026-02-15")));

        Assert.Equal("2026-02-19", Assert.Single(await EventsAsync(factory)).GetProperty("endsOn").GetString());
    }

    [Fact]
    public async Task AnUnreadablePlanIsReadAgainAndNotifiesOnceRepaired()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        Task SetBillingModeAsync(string billingMode) => ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE quotations.quotations SET project_plan_pricing = jsonb_set(project_plan_pricing, '{{billingMode}}', '"{{{billingMode}}}"')
            WHERE id = '{{{setup.Quotation.Id}}}'
            """);

        await SetBillingModeAsync("Weekly");
        Assert.Equal(0, await RunAsync(factory, WithinTheWindow));
        Assert.Empty(await EventsAsync(factory));
        Assert.Equal([projectId], await PendingAsync(factory, "2026-02-10"));

        await SetBillingModeAsync("Fixed");
        Assert.Equal(1, await RunAsync(factory, WithinTheWindow.AddMinutes(15)));
        Assert.Single(await EventsAsync(factory));
    }

    // El almacén de verdad, salvo mientras Failing: ahí lanza un error de la base por el mismo DbContext que usa el barrido.
    private sealed class SwitchableWindowStore(ProjectsDbContext dbContext, WindowStoreSwitch state) : IProjectSupportNoticeWindowStore
    {
        public async Task RecordAsync(
            Guid tenantId, IReadOnlyList<ProjectSupportNoticeWindow> windows, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // Sin ventanas (la página vacía del final) el de verdad no va a la base, así que ahí no hay qué falle.
            if (state.Failing && windows.Count > 0)
            {
                await dbContext.Database.ExecuteSqlRawAsync("SELECT 1 / 0", cancellationToken);
            }

            await new ProjectSupportNoticeWindowStore(dbContext).RecordAsync(tenantId, windows, now, cancellationToken);
        }
    }

    private sealed class WindowStoreSwitch
    {
        public bool Failing { get; set; } = true;
    }

    private static Action<IServiceCollection> WithSwitchableWindowStore(WindowStoreSwitch state) => services =>
    {
        services.AddSingleton(state);
        services.AddScoped<IProjectSupportNoticeWindowStore, SwitchableWindowStore>();
    };

    // Otro proyecto de la misma empresa, desde su propia cotización aprobada.
    private static async Task<Guid> CreateAnotherProjectAsync(QepApiFactory factory, Setup setup, string name, int supportDays)
    {
        var quotation = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, quotation.Id, QuotationBillingMode.Fixed, supportDays: supportDays);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = quotation.Id, name, responsibleMemberId = setup.Members.Worker.MembershipId });
        return (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    // La página se corta después de filtrar: con páginas de un proyecto, uno que la ventana deja fuera no puede dejar la primera vacía.
    [Fact]
    public async Task AClosingLeftOutByItsWindowDoesNotHideTheNextPage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectIds = new[]
        {
            await CreateProjectAsync(factory, setup),
            await CreateAnotherProjectAsync(factory, setup, "Segundo", supportDays: 30),
        };
        // La base ordena por Id: el menor es el de la primera página.
        var (first, second) = (projectIds.Min(), projectIds.Max());
        await CloseAsync(factory, setup, first, "2025-12-01");
        await CloseAsync(factory, setup, second);
        // Antes de que se abra la ventana del segundo y después de vencida la del primero: quedan las dos guardadas.
        Assert.Equal(0, await RunAsync(factory, DuringTheDayOf("2026-01-20")));

        var logger = new CapturingLogger<ProjectsSupportEndingWorker>();
        Assert.Equal(1, await RunAsync(factory, WithinTheWindow, logger, pageSize: 1));

        Assert.Equal(second, Assert.Single(await EventsAsync(factory)).GetProperty("projectId").GetGuid());
    }

    // Dos cierres del mismo día: uno de 30 días, que el 10 de febrero está por vencer, y uno sin días de soporte, que no puede avisar.
    private static async Task<(Guid Ending, Guid Without)> CloseOneEndingAndOneWithoutSupportAsync(QepApiFactory factory, Setup setup)
    {
        var ending = await CreateProjectAsync(factory, setup);
        var without = await CreateAnotherProjectAsync(factory, setup, "Sin soporte", supportDays: 0);
        await CloseAsync(factory, setup, ending);
        await CloseAsync(factory, setup, without);
        return (ending, without);
    }

    private static async Task<int> RunAsync(
        QepApiFactory factory, DateTimeOffset now, CapturingLogger<ProjectsSupportEndingWorker> logger, int? pageSize = null)
    {
        var worker = ActivatorUtilities.CreateInstance<ProjectsSupportEndingWorker>(factory.Services, logger);
        worker.PageSize = pageSize ?? worker.PageSize;
        return await worker.RunOnceAsync(now, Ct);
    }

    [Fact]
    public async Task AFailureSavingTheWindowsStillNotifiesAndTheyAreSavedOnTheNextRun()
    {
        var store = new WindowStoreSwitch();
        var (database, factory) = await OpenAsync(configureServices: WithSwitchableWindowStore(store));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var (ending, without) = await CloseOneEndingAndOneWithoutSupportAsync(factory, setup);
        var logger = new CapturingLogger<ProjectsSupportEndingWorker>();

        Assert.Equal(1, await RunAsync(factory, WithinTheWindow, logger));

        Assert.Equal(ending, Assert.Single(await EventsAsync(factory)).GetProperty("projectId").GetGuid());
        Assert.Contains(TenantId, Assert.Single(logger.Errors), StringComparison.Ordinal);
        Assert.Equal([without], await PendingAsync(factory, "2026-02-10"));

        store.Failing = false;
        Assert.Equal(0, await RunAsync(factory, WithinTheWindow.AddMinutes(15), logger));

        Assert.Empty(await PendingAsync(factory, "2026-02-10"));
        Assert.Single(logger.Errors);
    }

    // Con páginas de un proyecto, la segunda se lee con el mismo DbContext en el que falló el guardado de la primera.
    [Fact]
    public async Task AFailureSavingTheWindowsDoesNotStopTheNextPages()
    {
        var (database, factory) = await OpenAsync(configureServices: WithSwitchableWindowStore(new WindowStoreSwitch()));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var (ending, _) = await CloseOneEndingAndOneWithoutSupportAsync(factory, setup);
        var logger = new CapturingLogger<ProjectsSupportEndingWorker>();

        Assert.Equal(1, await RunAsync(factory, WithinTheWindow, logger, pageSize: 1));

        Assert.Equal(ending, Assert.Single(await EventsAsync(factory)).GetProperty("projectId").GetGuid());
        Assert.Equal(2, logger.Errors.Count);
    }

    // La red del cierre: un plazo corto que se cerró sin dejar su aviso (un pod viejo) lo recoge el barrido.
    [Fact]
    public async Task AShortTermClosedWithoutItsNoticeIsPickedUp()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory, supportDays: 7);
        var projectId = await CreateProjectAsync(factory, setup);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-5));
        await CloseAsync(factory, setup, projectId, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.Single(await EventsAsync(factory));
        await ExecuteSqlAsync(factory, $"DELETE FROM projects.project_support_notices WHERE project_id = '{projectId}'");
        await ExecuteSqlAsync(factory, $"DELETE FROM platform.outbox_messages WHERE event_name = '{SupportEvent}'");

        Assert.Equal(1, await RunAsync(factory, DateTimeOffset.UtcNow));

        Assert.Equal(projectId, Assert.Single(await EventsAsync(factory)).GetProperty("projectId").GetGuid());
        Assert.Equal(1, await CountMarksAsync(factory));
    }

    [Theory]
    [InlineData("Deleting")]
    [InlineData("ModuleOff")]
    [InlineData("Suspended")]
    public async Task ATenantBeingDeletedOffOrSuspendedIsNotNotified(string state)
    {
        var (database, factory) = await OpenAsync(configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectId = await CreateProjectAsync(factory, setup);
        await CloseAsync(factory, setup, projectId);
        switch (state)
        {
            case "Deleting":
                await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Guid.Parse(TenantId));
                break;
            case "ModuleOff":
                await ExecuteSqlAsync(
                    factory, $"DELETE FROM tenancy.tenant_modules WHERE tenant_id = '{TenantId}' AND module_key = 'projects'");
                break;
            default:
                await ChangeTenantStatusAsync(factory, suspend: true, WithinTheWindow);
                break;
        }

        Assert.Equal(0, await RunAsync(factory, WithinTheWindow));
        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, await CountMarksAsync(factory));

        // La eliminación no tiene vuelta; el módulo apagado y la suspensión sí, y al volver sale el aviso pendiente.
        if (state == "Deleting")
        {
            return;
        }

        if (state == "ModuleOff")
        {
            await SeedTenantAsync(factory, TenantId, [Modules.Tenancy.Domain.TenantModuleKeys.Projects]);
        }
        else
        {
            await ChangeTenantStatusAsync(factory, suspend: false, WithinTheWindow);
        }

        Assert.Equal(1, await RunAsync(factory, WithinTheWindow.AddMinutes(15)));
        Assert.Single(await EventsAsync(factory));
    }

    [Fact]
    public async Task EveryClosedProjectIsReachedAcrossPages()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpAsync(factory);
        var projectIds = new List<Guid> { await CreateProjectAsync(factory, setup) };
        using var manager = CreateManager(factory);
        for (var i = 0; i < 2; i++)
        {
            var quotation = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
            await ApproveWithBillingAsync(factory, quotation.Id, QuotationBillingMode.Fixed, supportDays: 30);
            using var created = await SendAsync(
                manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
                new { quotationId = quotation.Id, name = $"Proyecto {i}", responsibleMemberId = setup.Members.Worker.MembershipId });
            projectIds.Add((await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid());
        }

        foreach (var projectId in projectIds)
        {
            await CloseAsync(factory, setup, projectId);
        }

        // Una página de un solo proyecto: el recorrido tiene que pasar por tres páginas y por la vacía del final.
        var worker = ActivatorUtilities.CreateInstance<ProjectsSupportEndingWorker>(factory.Services);
        worker.PageSize = 1;

        Assert.Equal(3, await worker.RunOnceAsync(WithinTheWindow, Ct));

        Assert.Equal(
            projectIds.Order(),
            (await EventsAsync(factory)).Select(notice => notice.GetProperty("projectId").GetGuid()).Order());
    }
}
