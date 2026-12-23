using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Projects.Infrastructure;
using Npgsql;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectChargeDraftsApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// El proceso del corte mensual (spec 2026-12-23, tarjeta 653, pasos 5 a 8), de punta a punta contra Postgres. El host tiene los workers
/// apagados: la prueba arma el worker y llama a <c>RunOnceAsync</c> con el instante que quiere. Los proyectos son en blanco, sin día de corte
/// propio (el último del mes), y la empresa sembrada está en America/Bogota (UTC-5, sin horario de verano): su medianoche es a las 05:00Z.
/// </summary>
public sealed class ProjectsBillingCutWorkerTests
{
    private const string CutEvent = "projects.billing-cut.ready.v1";

    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly DateTimeOffset BeforeMidnight = new(2027, 3, 1, 4, 59, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Midnight = new(2027, 3, 1, 5, 0, 0, TimeSpan.Zero);

    private static Task<int> RunAsync(QepApiFactory factory, DateTimeOffset now) =>
        ActivatorUtilities.CreateInstance<ProjectsBillingCutWorker>(factory.Services)
            .RunOnceAsync(now, TestContext.Current.CancellationToken);

    /// <summary>Un proyecto en blanco con su historia, creado el día dado. <c>Company</c> es la empresa que factura, si la tiene.</summary>
    private sealed record Blank(Guid Project, Guid Story, Guid? Company);

    private static async Task<Blank> SeedBlankAsync(
        QepApiFactory factory, Members members, string createdOn = "2027-02-01", bool withCompany = true)
    {
        var project = await InsertBlankProjectAsync(factory, members.Lead.MembershipId);
        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET created_at = '{createdOn}T12:00:00Z' WHERE id = '{project}'");
        Guid? company = null;
        if (withCompany)
        {
            company = await SeedCompanyAsync(factory, Tenant);
            await ExecuteSqlAsync(
                factory,
                $"""
                INSERT INTO projects.project_billing_settings (project_id, tenant_id, version, billing_company_id, created_at, updated_at)
                VALUES ('{project}', '{TenantId}', 1, '{company}', now(), now())
                """);
        }

        var story = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project}', 1, 'Reporte', 'ToDo', false, 0, now(), now())
            """);
        return new Blank(project, story, company);
    }

    private static Task<Guid> LogAsync(QepApiFactory factory, Members members, Blank blank, string date) =>
        SeedEntryAsync(factory, blank.Project, blank.Story, members.Worker.MembershipId, date, 60);

    private static async Task<IReadOnlyList<JsonElement>> ChargesOfAsync(QepApiFactory factory, Guid projectId)
    {
        using var biller = CreateBillingClient(factory);
        return (await ProjectChargesApiTests.GetBillingAsync(biller, projectId)).GetProperty("charges").EnumerateArray().ToList();
    }

    private static (string?, string?, string?) DraftOf(JsonElement charge) =>
        (charge.GetProperty("status").GetString(), charge.GetProperty("periodFrom").GetString(), charge.GetProperty("periodTo").GetString());

    private static async Task<IReadOnlyList<JsonElement>> LinesOfAsync(QepApiFactory factory, Guid projectId, JsonElement charge)
    {
        using var biller = CreateBillingClient(factory);
        var detail = await ChargeAsync(biller, projectId, charge.GetProperty("id").GetGuid());
        return detail.GetProperty("lines").EnumerateArray().ToList();
    }

    private static async Task<IReadOnlyList<JsonElement>> EventsAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at, id", connection);
        command.Parameters.AddWithValue("name", CutEvent);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var events = new List<JsonElement>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            events.Add(JsonDocument.Parse(reader.GetString(0)).RootElement.Clone());
        }

        return events;
    }

    /// <summary>Lo que el worker registra, para afirmar qué falló y que ninguna réplica perdió contra el índice del borrador abierto.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors.Add(formatter(state, exception));
            }
        }
    }

    private static async Task<int> CountBlockedOnTheCounterAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE projects.project_charge_number_counters%'
            """,
            connection);
        return (int)(long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task TwoReplicasAtOnceLeaveOneDraftAndOneEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");
        // La fila del contador de la empresa, con el 7 como siguiente número: es la que la prueba retiene.
        await ExecuteSqlAsync(
            factory, $"INSERT INTO projects.project_charge_number_counters (tenant_id, next_value) VALUES ('{TenantId}', 7)");
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(TestContext.Current.CancellationToken);
        var holding = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var hold = new NpgsqlCommand(
            "SELECT 1 FROM projects.project_charge_number_counters WHERE tenant_id = @tenant FOR UPDATE", holder, holding))
        {
            hold.Parameters.AddWithValue("tenant", Tenant);
            await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var replicas = new[] { new CapturingLogger<ProjectsBillingCutWorker>(), new CapturingLogger<ProjectsBillingCutWorker>() };
        var runs = replicas
            .Select(logger => Task.Run(
                () => ActivatorUtilities.CreateInstance<ProjectsBillingCutWorker>(factory.Services, logger)
                    .RunOnceAsync(Midnight, TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken))
            .ToList();

        // Las dos réplicas tienen que estar esperando el candado antes de soltarlo: sin esta espera una podría terminar antes de que la otra
        // lea, y la prueba pasaría sin candado.
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (await CountBlockedOnTheCounterAsync(factory) < 2)
        {
            if (DateTime.UtcNow > deadline)
            {
                await holding.RollbackAsync(TestContext.Current.CancellationToken);
                Assert.Fail("The two replicas never both waited for the number counter.");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        await holding.CommitAsync(TestContext.Current.CancellationToken);
        var created = await Task.WhenAll(runs);

        Assert.Empty(replicas.SelectMany(logger => logger.Errors));
        Assert.Equal(1, created.Sum());
        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(7, charge.GetProperty("number").GetInt64());
        Assert.Equal(charge.GetProperty("id").GetGuid(), Assert.Single(await EventsAsync(factory)).GetProperty("chargeId").GetGuid());
        // La réplica que perdió no se quedó con un número: el siguiente cobro de la empresa toma el 8.
        var next = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, next, "2027-02-28");
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Equal(8, Assert.Single(await ChargesOfAsync(factory, next.Project)).GetProperty("number").GetInt64());
    }

    [Fact]
    public async Task TheDraftIsBornWhenTheCutDayEndsInTheCompanyZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");

        // A las 04:59Z todavía es 28 de febrero en Bogotá, aunque en UTC ya sea marzo: el día de corte no ha terminado.
        Assert.Equal(0, await RunAsync(factory, BeforeMidnight));
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));

        Assert.Equal(1, await RunAsync(factory, Midnight));

        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(("Draft", "2027-02-01", "2027-02-28"), DraftOf(charge));
        var message = Assert.Single(await EventsAsync(factory));
        Assert.Equal(charge.GetProperty("id").GetGuid(), message.GetProperty("chargeId").GetGuid());

        Assert.Equal(0, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Single(await EventsAsync(factory));
    }

    [Fact]
    public async Task ALateHourGoesInTheNextCut()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);

        // El corte de febrero corre sin horas; después se registra una de ese mes.
        Assert.Equal(0, await RunAsync(factory, Midnight));
        var entry = await LogAsync(factory, members, blank, "2027-02-20");
        await PriceTheBlankHourAsync(factory, new Ready(blank.Project, blank.Company!.Value, entry, blank.Story, members.Worker));

        Assert.Equal(0, await RunAsync(factory, new DateTimeOffset(2027, 3, 2, 5, 0, 0, TimeSpan.Zero)));
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));

        Assert.Equal(1, await RunAsync(factory, new DateTimeOffset(2027, 4, 1, 5, 0, 0, TimeSpan.Zero)));

        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(("Draft", "2027-03-01", "2027-03-31"), DraftOf(charge));
        var line = Assert.Single(await LinesOfAsync(factory, blank.Project, charge));
        Assert.Equal(entry, line.GetProperty("timeEntryId").GetGuid());
        Assert.True(line.GetProperty("late").GetBoolean());
    }

    [Fact]
    public async Task SeveralMissedCutsLeaveOneDraftUpToTheLast()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members, createdOn: "2027-01-01");
        var january = await LogAsync(factory, members, blank, "2027-01-15");
        var february = await LogAsync(factory, members, blank, "2027-02-15");
        var march = await LogAsync(factory, members, blank, "2027-03-15");
        await PriceTheBlankHourAsync(factory, new Ready(blank.Project, blank.Company!.Value, january, blank.Story, members.Worker));

        // Nadie corrió desde enero: la primera corrida es el 5 de abril.
        Assert.Equal(1, await RunAsync(factory, new DateTimeOffset(2027, 4, 5, 15, 0, 0, TimeSpan.Zero)));

        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(("Draft", "2027-03-01", "2027-03-31"), DraftOf(charge));
        Assert.Equal(
            [january, february, march],
            (await LinesOfAsync(factory, blank.Project, charge)).Select(line => line.GetProperty("timeEntryId").GetGuid()));
        Assert.Equal("2027-03-31", Assert.Single(await EventsAsync(factory)).GetProperty("cutOn").GetString());
    }

    /// <summary>El host con el reloj de la empresa en el instante de la corrida: las rutas reales validan la fecha del corte contra «hoy».</summary>
    private static Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenOnTheRunDayAsync() =>
        OpenAsync(configureServices: new MutableTenantClock(Midnight).Replace());

    private static async Task DeleteDraftAsync(QepApiFactory factory, Guid projectId, Guid chargeId)
    {
        using var biller = CreateBillingClient(factory);
        var version = (await ChargeAsync(biller, projectId, chargeId)).GetProperty("charge").GetProperty("version").GetInt64();
        using var deleted = await SendAsync(
            biller, HttpMethod.Delete, $"{ProjectsUrl()}/{projectId}/charges/{chargeId}", ifMatch: $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
    }

    [Fact]
    public async Task ADeletedCutDraftIsNotBornAgain()
    {
        var (database, factory) = await OpenOnTheRunDayAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");
        Assert.Equal(1, await RunAsync(factory, Midnight));
        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));

        await DeleteDraftAsync(factory, blank.Project, charge.GetProperty("id").GetGuid());

        Assert.Equal(0, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));
        Assert.Single(await EventsAsync(factory));
    }

    [Fact]
    public async Task AnOpenDraftUsesUpTheCut()
    {
        var (database, factory) = await OpenOnTheRunDayAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");
        using var biller = CreateBillingClient(factory);
        using var byHand = await CreateDraftAsync(biller, blank.Project, "2027-02-28");
        var draft = (await JsonOfAsync(byHand, HttpStatusCode.Created)).GetProperty("charge").GetProperty("id").GetGuid();

        Assert.Equal(0, await RunAsync(factory, Midnight));
        Assert.Equal(draft, Assert.Single(await ChargesOfAsync(factory, blank.Project)).GetProperty("id").GetGuid());

        // Al borrarlo las horas quedan libres, pero el corte ya se atendió: no nace otro con lo que alguien acababa de soltar.
        await DeleteDraftAsync(factory, blank.Project, draft);

        Assert.Equal(0, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));
        Assert.Empty(await EventsAsync(factory));
    }

    [Fact]
    public async Task AFailingProjectDoesNotStopTheOthers()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var first = await SeedBlankAsync(factory, members);
        var second = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, first, "2027-02-28");
        await LogAsync(factory, members, second, "2027-02-28");
        // El alta del que se atiende primero falla en la base: un disparador rechaza el cobro de ese proyecto. Es un borde, no un doble.
        var failing = new[] { first.Project, second.Project }.Order().First();
        var healthy = failing == first.Project ? second.Project : first.Project;
        await ExecuteSqlAsync(
            factory,
            $"""
            CREATE FUNCTION projects.refuse_charge() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'charge refused'; END; $$;
            CREATE TRIGGER refuse_charge BEFORE INSERT ON projects.project_charges
                FOR EACH ROW WHEN (NEW.project_id = '{failing}') EXECUTE FUNCTION projects.refuse_charge();
            """);
        var logger = new CapturingLogger<ProjectsBillingCutWorker>();

        var created = await ActivatorUtilities.CreateInstance<ProjectsBillingCutWorker>(factory.Services, logger)
            .RunOnceAsync(Midnight, TestContext.Current.CancellationToken);

        // El otro quedó con su borrador y el que falló se registró con su id y el tipo de la excepción, sin nombres.
        Assert.Equal(1, created);
        Assert.Single(await ChargesOfAsync(factory, healthy));
        Assert.Empty(await ChargesOfAsync(factory, failing));
        var error = Assert.Single(logger.Errors);
        Assert.Contains(failing.ToString(), error, StringComparison.Ordinal);
        Assert.Contains("DbUpdateException", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Proyecto en blanco", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Verde Esencial", error, StringComparison.Ordinal);

        // Su marca no avanzó: se reintenta en la corrida siguiente.
        await ExecuteSqlAsync(factory, "DROP TRIGGER refuse_charge ON projects.project_charges");
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Single(await ChargesOfAsync(factory, failing));
        Assert.Equal(2, (await EventsAsync(factory)).Count);
    }

    [Fact]
    public async Task ACutWaitsForTheBillingCompany()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members, withCompany: false);
        await LogAsync(factory, members, blank, "2027-02-28");

        Assert.Equal(0, await RunAsync(factory, Midnight));
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));

        var company = await SeedCompanyAsync(factory, Tenant);
        using var biller = CreateBillingClient(factory);
        using var chosen = await SendAsync(
            biller, HttpMethod.Put, $"{ProjectsUrl()}/{blank.Project}/billing/settings",
            new { cutDay = (int?)null, billingCompanyId = company, billingAccount = (object?)null }, ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);

        Assert.Equal(1, await RunAsync(factory, Midnight.AddDays(10)));

        var charge = Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(("Draft", "2027-02-01", "2027-02-28"), DraftOf(charge));
    }

    [Fact]
    public async Task ASuspendedTenantIsCutWhenItIsActiveAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");
        await ChangeTenantStatusAsync(factory, suspend: true);

        // Suspendida no recibe servicio: ni borrador ni evento. (La API no la atiende: el cobro se mira después de reactivarla.)
        Assert.Equal(0, await RunAsync(factory, Midnight));
        Assert.Empty(await EventsAsync(factory));

        await ChangeTenantStatusAsync(factory, suspend: false);
        Assert.Empty(await ChargesOfAsync(factory, blank.Project));
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Single(await ChargesOfAsync(factory, blank.Project));
        Assert.Single(await EventsAsync(factory));
    }

    private static async Task ChangeTenantStatusAsync(QepApiFactory factory, bool suspend)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
        var tenant = await tenancy.Tenants.FindAsync(
            [new Modules.Tenancy.Domain.TenantId(Tenant)], TestContext.Current.CancellationToken);
        Assert.NotNull(tenant);
        if (suspend)
        {
            tenant.Suspend(Modules.Tenancy.Domain.ChangeReason.Nonpayment, Midnight);
        }
        else
        {
            tenant.Reactivate(Modules.Tenancy.Domain.ChangeReason.Correction, Midnight);
        }

        await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ATenantBeingDeletedGetsNoDraft()
    {
        var (database, factory) = await OpenAsync(configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var blank = await SeedBlankAsync(factory, members);
        await LogAsync(factory, members, blank, "2027-02-28");
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);

        Assert.Equal(0, await RunAsync(factory, Midnight));

        Assert.Empty(await EventsAsync(factory));
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM projects.project_charges", connection);
        Assert.Equal(0L, await count.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EveryProjectOfTheCompanyIsCutAcrossPages()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projects = new List<Blank>();
        for (var i = 0; i < 3; i++)
        {
            var blank = await SeedBlankAsync(factory, members);
            await LogAsync(factory, members, blank, "2027-02-28");
            projects.Add(blank);
        }

        // Una página de un solo proyecto: el recorrido pasa por tres páginas y por la vacía del final.
        var worker = ActivatorUtilities.CreateInstance<ProjectsBillingCutWorker>(factory.Services);
        worker.PageSize = 1;

        Assert.Equal(3, await worker.RunOnceAsync(Midnight, TestContext.Current.CancellationToken));

        foreach (var blank in projects)
        {
            Assert.Single(await ChargesOfAsync(factory, blank.Project));
        }
    }
}
