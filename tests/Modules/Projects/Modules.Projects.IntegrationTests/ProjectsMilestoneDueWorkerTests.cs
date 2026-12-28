using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure;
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
/// El proceso que deja cobrables los hitos por fecha (spec 2026-12-22, tarjeta 640, pasos 4 a 7), de punta a punta contra Postgres. El host
/// tiene los workers apagados: la prueba arma el worker y llama a <c>RunOnceAsync</c> con el instante que quiere, así que «el día del hito»
/// es un argumento y no una espera. El hito «Cierre» vence el 2027-03-31 y la empresa sembrada está en America/Bogota (UTC-5, sin horario de
/// verano): su medianoche es a las 05:00Z. Cada prueba lee el cobro por <c>GET …/billing</c> y el evento del outbox, no sólo el conteo.
/// </summary>
public sealed class ProjectsMilestoneDueWorkerTests
{
    private const string DueEvent = "projects.milestone.due.v1";

    private static readonly DateTimeOffset BeforeMidnight = new(2027, 3, 31, 4, 59, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Midnight = new(2027, 3, 31, 5, 0, 0, TimeSpan.Zero);

    private static Task<int> RunAsync(QepApiFactory factory, DateTimeOffset now) =>
        ActivatorUtilities.CreateInstance<ProjectsMilestoneDueWorker>(factory.Services)
            .RunOnceAsync(now, TestContext.Current.CancellationToken);

    private static Task<IReadOnlyList<JsonElement>> EventsAsync(QepApiFactory factory) => OutboxPayloadsAsync(factory, DueEvent);

    [Fact]
    public async Task TwoReplicasAtOnceLeaveOneChargeAndOneEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);
        // Marcar otro hito a mano crea la fila del contador de la empresa: es la que la prueba retiene.
        await ChargeAsync(biller, projectId, AdvanceMilestone);

        var (created, replicas) = await RunTwoReplicasAtOnceAsync(factory);

        Assert.Equal(1, created.Sum());
        Assert.Empty(replicas.SelectMany(logger => logger.Errors));
        var message = Assert.Single(await EventsAsync(factory));
        var billing = await GetBillingAsync(biller, projectId);
        var charges = billing.GetProperty("charges").EnumerateArray().ToList();
        // El cobro a mano es el 1 y el del proceso el 2, sin hueco: el número que tomó la réplica que perdió volvió.
        Assert.Equal([2L, 1L], charges.Select(charge => charge.GetProperty("number").GetInt64()));
        Assert.Equal(message.GetProperty("chargeId").GetGuid(), charges[0].GetProperty("id").GetGuid());
        Assert.Equal("Cierre", charges[0].GetProperty("concept").GetString());
    }

    /// <summary>Dos réplicas a la vez, retenidas en el candado del contador de cobros hasta que las dos lo están esperando. La fila del contador
    /// ya tiene que existir.</summary>
    private static async Task<(IReadOnlyList<int> Created, IReadOnlyList<CapturingLogger<ProjectsMilestoneDueWorker>> Replicas)>
        RunTwoReplicasAtOnceAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(TestContext.Current.CancellationToken);
        var holding = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var hold = new NpgsqlCommand(
            "SELECT 1 FROM projects.project_charge_number_counters WHERE tenant_id = @tenant FOR UPDATE", holder, holding))
        {
            hold.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var replicas = new[] { new CapturingLogger<ProjectsMilestoneDueWorker>(), new CapturingLogger<ProjectsMilestoneDueWorker>() };
        var runs = replicas
            .Select(logger => Task.Run(
                () => ActivatorUtilities.CreateInstance<ProjectsMilestoneDueWorker>(factory.Services, logger)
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
        return (await Task.WhenAll(runs), replicas);
    }

    [Fact]
    public async Task TheMilestoneOfTheDayTakesItsOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);
        // La orden se escribe por el repositorio: subir su archivo lo cubre ClientPurchaseOrdersApiTests.
        var order = ClientPurchaseOrder.Create(
            Guid.Parse(TenantId), projectId,
            new ClientPurchaseOrderData("OC-2026-311", new DateOnly(2027, 3, 1), null, "USD", null, Guid.CreateVersion7(), "oc.pdf", [ClosingMilestone]),
            DateTimeOffset.UtcNow);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>().Add(order);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, await RunAsync(factory, Midnight));

        var charge = Assert.Single((await GetBillingAsync(biller, projectId)).GetProperty("charges").EnumerateArray().ToList());
        Assert.Equal("OC-2026-311", charge.GetProperty("purchaseOrder").GetProperty("number").GetString());
    }

    [Fact]
    public async Task TheMilestoneOfTheDayIsBornWithItsPreInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);

        Assert.Equal(1, await RunAsync(factory, Midnight));

        var billing = await GetBillingAsync(biller, projectId);
        var charge = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Cierre", charge.GetProperty("concept").GetString());
        var preInvoice = charge.GetProperty("preInvoice");
        Assert.Equal(1, preInvoice.GetProperty("number").GetInt64());
        Assert.Equal("Generated", preInvoice.GetProperty("status").GetString());
        Assert.Equal("100-USD", preInvoice.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
        // La auditoría es del sistema, como la del cobro.
        Assert.Equal(1, await CountSystemPreInvoiceEntriesAsync(factory));
    }

    [Fact]
    public async Task TwoReplicasAtOnceLeaveOnePreInvoice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        await ChargeAsync(biller, projectId, AdvanceMilestone);

        var (created, replicas) = await RunTwoReplicasAtOnceAsync(factory);

        Assert.Equal(1, created.Sum());
        Assert.Empty(replicas.SelectMany(logger => logger.Errors));
        var charges = (await GetBillingAsync(biller, projectId)).GetProperty("charges").EnumerateArray().ToList();
        // Sin hueco: la del cobro marcado a mano es la 1 y la del proceso, la 2.
        Assert.Equal([2L, 1L], charges.Select(charge => charge.GetProperty("preInvoice").GetProperty("number").GetInt64()));
    }

    private static async Task<long> CountSystemPreInvoiceEntriesAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM audit.entries WHERE action = 'projects.pre_invoice.generated' AND actor_type = 'System'", connection);
        return (long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task TheMilestoneIsChargeableOnItsDayInTheCompanyZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);

        // A las 04:59Z todavía es 30 de marzo en Bogotá, aunque en UTC ya sea el 31: nada se cobra.
        Assert.Equal(0, await RunAsync(factory, BeforeMidnight));
        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, (await GetBillingAsync(biller, projectId)).GetProperty("charges").GetArrayLength());

        Assert.Equal(1, await RunAsync(factory, Midnight));

        var billing = await GetBillingAsync(biller, projectId);
        var charge = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Cierre", charge.GetProperty("concept").GetString());
        Assert.Equal("Confirmed", charge.GetProperty("status").GetString());
        var chargeId = charge.GetProperty("id").GetGuid();
        // El cobro cuelga del hito de la fecha; los de anticipo, entrega y soporte siguen sin cobro.
        var milestones = billing.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(
            [null, null, chargeId, null],
            milestones.Select(milestone => milestone.GetProperty("chargeId").ValueKind == JsonValueKind.Null
                ? (Guid?)null
                : milestone.GetProperty("chargeId").GetGuid()));
        Assert.Equal(JsonValueKind.Null, billing.GetProperty("support").GetProperty("chargeId").ValueKind);
        var message = Assert.Single(await EventsAsync(factory));
        Assert.Equal(chargeId, message.GetProperty("chargeId").GetGuid());
    }

    [Fact]
    public async Task ADayWithTheProcessOffIsRecoveredOnTheNextRun()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBillingClient(factory);

        // Nadie corrió el 31 de marzo: la primera corrida es cinco días después.
        Assert.Equal(1, await RunAsync(factory, new DateTimeOffset(2027, 4, 5, 15, 0, 0, TimeSpan.Zero)));

        var message = Assert.Single(await EventsAsync(factory));
        Assert.Equal("2027-03-31", message.GetProperty("dueOn").GetString());
        Assert.Equal(projectId, message.GetProperty("projectId").GetGuid());
        Assert.Equal(1, (await GetBillingAsync(biller, projectId)).GetProperty("charges").GetArrayLength());

        Assert.Equal(0, await RunAsync(factory, new DateTimeOffset(2027, 4, 5, 15, 15, 0, TimeSpan.Zero)));

        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, (await GetBillingAsync(biller, projectId)).GetProperty("charges").GetArrayLength());
    }

    [Fact]
    public async Task AMilestoneMarkedByHandIsNotChargedAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        // Una persona lo marca antes de su fecha, por la ruta de siempre.
        var marked = await ChargeAsync(biller, projectId, ClosingMilestone);

        Assert.Equal(0, await RunAsync(factory, Midnight));

        var billing = await GetBillingAsync(biller, projectId);
        var charge = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal(marked.GetProperty("id").GetGuid(), charge.GetProperty("id").GetGuid());
        Assert.Empty(await EventsAsync(factory));
    }

    public static TheoryData<string> VoidedWays => new() { "Milestone", "Charge" };

    [Theory]
    [MemberData(nameof(VoidedWays))]
    public async Task AVoidedMilestoneOrChargeIsNotMarkedAgain(string way)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        if (way == "Milestone")
        {
            // Anular el hito pendiente crea un cobro que nace anulado.
            using var voided = await SendAsync(
                biller, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/milestones/{ClosingMilestone}/void", Reason);
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }
        else
        {
            var marked = await ChargeAsync(biller, projectId, ClosingMilestone);
            using var voided = await VoidChargeAsync(
                biller, projectId, marked.GetProperty("id").GetGuid(), Reason, $"\"{marked.GetProperty("version").GetInt64()}\"");
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        Assert.Equal(0, await RunAsync(factory, Midnight));

        var billing = await GetBillingAsync(biller, projectId);
        var charge = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Voided", charge.GetProperty("status").GetString());
        Assert.Empty(await EventsAsync(factory));
    }

    private static async Task<int> ChargeCountAsync(QepApiFactory factory, Guid projectId)
    {
        using var biller = CreateBillingClient(factory);
        return (await GetBillingAsync(biller, projectId)).GetProperty("charges").GetArrayLength();
    }

    [Fact]
    public async Task ATenantBeingDeletedGetsNoCharge()
    {
        var (database, factory) = await OpenAsync(configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Guid.Parse(TenantId));

        Assert.Equal(0, await RunAsync(factory, Midnight));

        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, await ChargeCountAsync(factory, projectId));
    }

    [Fact]
    public async Task ATenantWithProjectsOffIsChargedWhenItIsTurnedOn()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        await ExecuteSqlAsync(
            factory, $"DELETE FROM tenancy.tenant_modules WHERE tenant_id = '{TenantId}' AND module_key = 'projects'");

        // Con Proyectos apagado ni se cobra ni se marca nada.
        Assert.Equal(0, await RunAsync(factory, Midnight));
        Assert.Empty(await EventsAsync(factory));

        // Al prenderlo, el hito que quedó pendiente se cobra en la corrida siguiente.
        await SeedTenantAsync(factory, TenantId, [Modules.Tenancy.Domain.TenantModuleKeys.Projects]);
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));

        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, await ChargeCountAsync(factory, projectId));
    }

    [Fact]
    public async Task ASuspendedTenantIsChargedWhenItIsActiveAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        await ChangeTenantStatusAsync(factory, suspend: true, Midnight);

        // Suspendida no recibe servicio: ni cobro ni evento (la campana descarta los de más de un día).
        Assert.Equal(0, await RunAsync(factory, Midnight));
        // (La API no atiende a una empresa suspendida: el cobro se verifica después de reactivarla.)
        Assert.Empty(await EventsAsync(factory));

        await ChangeTenantStatusAsync(factory, suspend: false, Midnight);
        Assert.Equal(0, await ChargeCountAsync(factory, projectId));
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));

        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, await ChargeCountAsync(factory, projectId));
    }

    [Fact]
    public async Task AFailingMilestoneDoesNotStopTheOthers()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var first = await CreateProjectAsync(factory, setup);
        // Una segunda cotización aprobada del mismo cliente, con el mismo hito «Cierre» vencido.
        var second = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, second.Id, QuotationBillingMode.Fixed);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = second.Id, name = "Tienda en línea", responsibleMemberId = setup.Members.Worker.MembershipId });
        var secondId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        // El alta del que se cobra primero falla en la base: un disparador rechaza el cobro de ese proyecto. Es un borde, no un doble.
        var failing = new[] { first, secondId }.Min();
        var healthy = failing == first ? secondId : first;
        await ExecuteSqlAsync(
            factory,
            $"""
            CREATE FUNCTION projects.refuse_charge() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'charge refused'; END; $$;
            CREATE TRIGGER refuse_charge BEFORE INSERT ON projects.project_charges
                FOR EACH ROW WHEN (NEW.project_id = '{failing}') EXECUTE FUNCTION projects.refuse_charge();
            """);
        var logger = new CapturingLogger<ProjectsMilestoneDueWorker>();

        var created1 = await ActivatorUtilities.CreateInstance<ProjectsMilestoneDueWorker>(factory.Services, logger)
            .RunOnceAsync(Midnight, TestContext.Current.CancellationToken);

        // El otro quedó cobrado y el que falló se registró con su id y el tipo de la excepción, sin nombres ni montos.
        Assert.Equal(1, created1);
        Assert.Equal(1, await ChargeCountAsync(factory, healthy));
        Assert.Equal(0, await ChargeCountAsync(factory, failing));
        var error = Assert.Single(logger.Errors);
        Assert.Contains(failing.ToString(), error, StringComparison.Ordinal);
        Assert.Contains("DbUpdateException", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Tienda en línea", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Portal de pacientes", error, StringComparison.Ordinal);

        // Se reintenta en el tick siguiente porque sigue sin cobro.
        await ExecuteSqlAsync(factory, "DROP TRIGGER refuse_charge ON projects.project_charges");
        Assert.Equal(1, await RunAsync(factory, Midnight.AddMinutes(15)));
        Assert.Equal(1, await ChargeCountAsync(factory, failing));
        Assert.Equal(2, (await EventsAsync(factory)).Count);
    }

    // Un nombre desconocido tumba la consulta al materializar el jsonb; un número desconocido materializa y lanza al traducirlo.
    [Theory]
    [InlineData("\"Weekly\"")]
    [InlineData("99")]
    public async Task AProjectWithAnUnreadablePlanDoesNotStopTheOthers(string trigger)
    {
        var logger = new CapturingLogger<ProjectBillingPlanReader>();
        var (database, factory) = await OpenAsync(
            configureServices: services => services.AddSingleton<ILogger<ProjectBillingPlanReader>>(logger));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var broken = await CreateProjectAsync(factory, setup);
        var second = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, second.Id, QuotationBillingMode.Fixed);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = second.Id, name = "Tienda en línea", responsibleMemberId = setup.Members.Worker.MembershipId });
        var healthy = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE quotations.quotations SET project_approval = jsonb_set(project_approval, '{{milestones,0,trigger}}', '{{{trigger}}}')
            WHERE id = '{{{setup.Quotation.Id}}}'
            """);

        Assert.Equal(1, await RunAsync(factory, Midnight));

        Assert.Equal(1, await ChargeCountAsync(factory, healthy));
        var message = Assert.Single(await EventsAsync(factory));
        Assert.Equal(healthy, message.GetProperty("projectId").GetGuid());
        var error = Assert.Single(logger.Errors);
        Assert.Contains(broken.ToString(), error, StringComparison.Ordinal);
        Assert.DoesNotContain("Portal de pacientes", error, StringComparison.Ordinal);
    }

    // Tarjeta 720: el adaptador omite la cotización ilegible y deja rastro de cuál fue y qué pasó, sin nombres, montos ni el mensaje.
    [Theory]
    [InlineData("\"Weekly\"", "JsonException")]
    [InlineData("99", "ArgumentOutOfRangeException")]
    public async Task TheBillingPlanSourceLogsTheQuotationItLeavesOut(string billingMode, string exceptionType)
    {
        var logs = new CategoryLogs("Bootstrapper.ProjectsBillingPlanSource");
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<ILoggerProvider>(logs));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var broken = setup.Quotation.Id;
        var healthy = (await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId)).Id;
        await ApproveWithBillingAsync(factory, healthy, QuotationBillingMode.Fixed);
        await ExecuteSqlAsync(
            factory,
            $$$"""
            UPDATE quotations.quotations SET project_plan_pricing = jsonb_set(project_plan_pricing, '{{billingMode}}', '{{{billingMode}}}')
            WHERE id = '{{{broken}}}'
            """);
        await using var scope = factory.Services.CreateAsyncScope();

        var plans = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>()
            .FindManyAsync(Guid.Parse(TenantId), [broken, healthy], TestContext.Current.CancellationToken);

        Assert.Equal([healthy], plans.Keys);
        var (level, message, exception) = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.Equal(
            $"The frozen billing plan of quotation {broken} cannot be read ({exceptionType}); it is left out.",
            message);
        Assert.Null(exception);
    }

    private sealed class CategoryLogs(string category) : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => categoryName == category ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception), exception));

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task EveryProjectOfTheCompanyIsChargedAcrossPages()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectIds = new List<Guid> { await CreateProjectAsync(factory, setup) };
        using var manager = CreateManager(factory);
        for (var i = 0; i < 2; i++)
        {
            var quotation = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
            await ApproveWithBillingAsync(factory, quotation.Id, QuotationBillingMode.Fixed);
            using var created = await SendAsync(
                manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
                new { quotationId = quotation.Id, name = $"Proyecto {i}", responsibleMemberId = setup.Members.Worker.MembershipId });
            projectIds.Add((await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid());
        }

        // Una página de un solo proyecto: el recorrido tiene que pasar por tres páginas y por la vacía o corta del final.
        var worker = ActivatorUtilities.CreateInstance<ProjectsMilestoneDueWorker>(factory.Services);
        worker.PageSize = 1;

        Assert.Equal(3, await worker.RunOnceAsync(Midnight, TestContext.Current.CancellationToken));

        foreach (var projectId in projectIds)
        {
            Assert.Equal(1, await ChargeCountAsync(factory, projectId));
        }

        Assert.Equal(3, (await EventsAsync(factory)).Count);
    }

    // Tarjeta 804: en un cancelado ninguna fecha se vuelve cobrable sola; al reabrirlo, la corrida siguiente cobra la vencida.
    [Fact]
    public async Task ACancelledProjectIsChargedOnlyAfterReopening()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        var version = await BoardVersionAsync(factory, projectId);
        using var cancelled = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/cancel", new { reason = "El cliente no sigue" },
            ifMatch: $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        Assert.Equal(0, await RunAsync(factory, Midnight));
        Assert.Empty(await EventsAsync(factory));
        Assert.Equal(0, await ChargeCountAsync(factory, projectId));

        using var reopened = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/reopen", ifMatch: $"\"{version + 1}\"");
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);

        Assert.Equal(1, await RunAsync(factory, Midnight));
        Assert.Single(await EventsAsync(factory));
        Assert.Equal(1, await ChargeCountAsync(factory, projectId));
    }

    [Fact]
    public async Task APausedProjectIsChargedToo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        var version = await BoardVersionAsync(factory, projectId);
        using var paused = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/pause", ifMatch: $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);

        Assert.Equal(1, await RunAsync(factory, Midnight));

        Assert.Single(await EventsAsync(factory));
    }
}
