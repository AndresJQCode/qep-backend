using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.FollowUp;
using Modules.Tenancy.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El barrido del seguimiento de las cotizaciones de proyecto (spec 796, R2, R3, CA-2 y CA-3) contra Postgres. El barrido lee toda la
/// base, así que cada prueba levanta su propio host sin workers, arma el worker y llama a <c>RunOnceAsync</c> con el instante que
/// quiere: el plazo es un argumento y no una espera. Cada prueba lee los eventos del outbox, no sólo el conteo.
/// </summary>
public sealed class ProjectQuotationFollowUpWorkerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachNoticeGoesOutOncePerSend()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, sent);

        await RunAsync(factory, due.AddDays(-13));
        Assert.Empty(await NoticesAsync(factory, sent.Quotation.Id));

        await RunAsync(factory, due);
        await RunAsync(factory, due);

        var notice = Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));
        Assert.Equal(setup.LeadId, notice.GetProperty("leadMemberId").GetGuid());

        using var resend = await PostSendAsync(setup, sent.Quotation);
        var resent = await ReadAsync(resend, HttpStatusCode.OK);
        var second = await DueAsync(setup, sent with { Quotation = resent });
        await RunAsync(factory, second.AddDays(-13));
        Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));

        await RunAsync(factory, second);

        var links = (await NoticesAsync(factory, sent.Quotation.Id)).Select(payload => payload.GetProperty("linkId").GetGuid()).ToList();
        Assert.Equal(2, links.Distinct().Count());
    }

    [Fact]
    public async Task TheExpiringNoticeGoesOutOnceFromItsDay()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        var validUntil = DateOnly.FromDateTime(sent.Quotation.SentAt!.Value.UtcDateTime).AddDays(10);
        await SetValidUntilAsync(setup, sent.Quotation.Id, validUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        // A las 17:00 UTC es el mismo día en la zona de la empresa. El aviso sale desde tres días antes de la vigencia.
        var dueDay = new DateTimeOffset(validUntil.AddDays(-3), new TimeOnly(17, 0), TimeSpan.Zero);

        await RunAsync(factory, dueDay.AddDays(-1));
        Assert.Empty(await NoticesAsync(factory, sent.Quotation.Id, ProjectQuotationEventNames.Expiring));

        await RunAsync(factory, dueDay);
        Assert.Single(await NoticesAsync(factory, sent.Quotation.Id, ProjectQuotationEventNames.Expiring));

        await RunAsync(factory, dueDay);
        Assert.Single(await NoticesAsync(factory, sent.Quotation.Id, ProjectQuotationEventNames.Expiring));
    }

    [Fact]
    public async Task TwoReplicasAtOnceLeaveOneEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, sent);
        var link = Assert.Single(await LinksOfAsync(factory, sent.Quotation.Id));
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Token);
        await using var holding = await holder.BeginTransactionAsync(Token);
        await using (var hold = new NpgsqlCommand(
            "SELECT 1 FROM quotations.project_approval_links WHERE id = @id FOR UPDATE", holder, holding))
        {
            hold.Parameters.AddWithValue("id", link.Id);
            await hold.ExecuteNonQueryAsync(Token);
        }

        var replicas = new[] { new CapturingLogger(), new CapturingLogger() };
        var runs = replicas.Select(logger => Task.Run(() => RunAsync(factory, due, logger), Token)).ToList();
        await WaitForTwoBlockedAsync(database.GetConnectionString());
        await holding.CommitAsync(Token);
        var published = await Task.WhenAll(runs);

        Assert.Equal(1, published.Sum());
        Assert.Empty(replicas.SelectMany(logger => logger.Errors));
        Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));
    }

    [Fact]
    public async Task SendsBeforeTheDeployAreNeverNotified()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, sent);
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE quotations.project_approval_links SET follow_up = false WHERE quotation_id = '{sent.Quotation.Id}'"));

        await RunAsync(factory, due);
        Assert.Empty(await NoticesAsync(factory, sent.Quotation.Id));

        using var resend = await PostSendAsync(setup, sent.Quotation);
        var resent = await ReadAsync(resend, HttpStatusCode.OK);
        await RunAsync(factory, await DueAsync(setup, sent with { Quotation = resent }));

        Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));
    }

    [Theory]
    [InlineData("request-changes")]
    [InlineData("reject")]
    public async Task AnAnsweredQuotationIsNotNotifiedEvenAfterEditingItsHeader(string route)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, sent);
        using var client = PublicClient(factory);
        object body = route == "reject"
            ? new { token = sent.Token, reason = "No por ahora" }
            : new { token = sent.Token, comment = "Quitar la app móvil" };
        using var answer = await PublicPostAsync(client, sent.Slug, route, body);
        await JsonOfAsync(answer, HttpStatusCode.OK);
        await EditHeaderAsync(setup, sent.Quotation.Id, setup.LeadId);

        await RunAsync(factory, due);

        Assert.Empty(await NoticesAsync(factory, sent.Quotation.Id));
    }

    [Fact]
    public async Task EditingTheHeaderKeepsTheFollowUp()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, sent);
        var (newLeadId, _) = await SeedProjectMemberAsync(factory, setup.TenantId, "Lina Líder");
        await EditHeaderAsync(setup, sent.Quotation.Id, newLeadId);

        await RunAsync(factory, due);

        var notice = Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));
        Assert.Equal(newLeadId, notice.GetProperty("leadMemberId").GetGuid());
    }

    [Fact]
    public async Task ApprovedVoidedExpiredOrRevertedSendsAreNotNotified()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var approved = await SentAndValidAsync(setup);
        var voided = await SentAndValidAsync(setup);
        var expired = await SentAndValidAsync(setup);
        var reverted = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, reverted);
        using var client = PublicClient(factory);
        using var approval = await PublicApproveAsync(client, approved.Slug, approved.Token);
        await JsonOfAsync(approval, HttpStatusCode.OK);
        using var voiding = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Quotation.Id}/void",
            ifMatch: voided.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, voiding.StatusCode);
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE quotations.quotations SET status = 'Expired' WHERE id = '{expired.Quotation.Id}'"));
        // Lo que deja un correo rechazado: borrador y el enlace revocado.
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE quotations.quotations SET status = 'Draft' WHERE id = '{reverted.Quotation.Id}'"));
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE quotations.project_approval_links SET revoked_at = now() WHERE quotation_id = '{reverted.Quotation.Id}'"));

        var published = await RunAsync(factory, due);

        Assert.Equal(0, published);
        foreach (var sent in new[] { approved, voided, expired, reverted })
        {
            Assert.Empty(await NoticesAsync(factory, sent.Quotation.Id));
        }
    }

    [Fact]
    public async Task ATenantBeingDeletedSuspendedOrWithProjectsOffIsNotMarked()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var deleted = await ProjectPricingSupport.SetUpAsync(factory);
        var suspended = await ProjectPricingSupport.SetUpAsync(factory);
        var off = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = deleted.Manager;
        using var __ = suspended.Manager;
        using var ___ = off.Manager;
        var ofDeleted = await SentAndValidAsync(deleted);
        var ofSuspended = await SentAndValidAsync(suspended);
        var ofOff = await SentAndValidAsync(off);
        var due = await DueAsync(off, ofOff);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, deleted.TenantId);
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE tenancy.tenants SET status = 'Suspended' WHERE id = '{suspended.TenantId}'"));
        await DisableModuleAsync(factory, off.TenantId, TenantModuleKeys.Projects);

        Assert.Equal(0, await RunAsync(factory, due));
        foreach (var sent in new[] { ofDeleted, ofSuspended, ofOff })
        {
            Assert.Null(Assert.Single(await LinksOfAsync(factory, sent.Quotation.Id)).AwaitingReplyNotifiedAt);
        }

        await EnableModuleAsync(factory, off.TenantId, TenantModuleKeys.Projects);

        Assert.Equal(1, await RunAsync(factory, due));
        Assert.Single(await NoticesAsync(factory, ofOff.Quotation.Id));
    }

    // La marca se intenta sin pasar por la lista: las condiciones tienen que estar en la propia sentencia que marca.
    [Fact]
    public async Task MarkingRefusesASendThatNoLongerWaits()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        var other = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var ___ = other.Manager;
        using var ____ = other.Estimator;
        var answered = await SentAndValidAsync(setup);
        var revoked = await SentAndValidAsync(setup);
        var voided = await SentAndValidAsync(setup);
        var waiting = await SentAndValidAsync(setup);
        using var client = PublicClient(factory);
        using var answer = await PublicPostAsync(
            client, answered.Slug, "request-changes", new { token = answered.Token, comment = "Quitar la app móvil" });
        await JsonOfAsync(answer, HttpStatusCode.OK);
        await EditHeaderAsync(setup, answered.Quotation.Id, setup.LeadId);
        Assert.Equal(1, await ExecuteSqlAsync(
            factory, $"UPDATE quotations.project_approval_links SET revoked_at = now() WHERE quotation_id = '{revoked.Quotation.Id}'"));
        using var voiding = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Quotation.Id}/void",
            ifMatch: voided.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, voiding.StatusCode);

        foreach (var sent in new[] { answered, revoked, voided })
        {
            Assert.False(await TryMarkAsync(factory, setup.TenantId, sent));
            Assert.Null(Assert.Single(await LinksOfAsync(factory, sent.Quotation.Id)).AwaitingReplyNotifiedAt);
        }

        Assert.False(await TryMarkAsync(factory, other.TenantId, waiting));
        Assert.Null(Assert.Single(await LinksOfAsync(factory, waiting.Quotation.Id)).AwaitingReplyNotifiedAt);

        Assert.True(await TryMarkAsync(factory, setup.TenantId, waiting));
        Assert.False(await TryMarkAsync(factory, setup.TenantId, waiting));
        Assert.NotNull(Assert.Single(await LinksOfAsync(factory, waiting.Quotation.Id)).AwaitingReplyNotifiedAt);
    }

    [Fact]
    public async Task EveryPageIsRead()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotations = new List<Sent>();
        for (var index = 0; index < 5; index++)
        {
            quotations.Add(await SentAndValidAsync(setup));
        }

        var worker = ActivatorUtilities.CreateInstance<ProjectQuotationFollowUpWorker>(factory.Services);
        worker.PageSize = 2;

        var published = await worker.RunOnceAsync(await DueAsync(setup, quotations[^1]), Token);

        Assert.Equal(5, published);
        foreach (var sent in quotations)
        {
            Assert.Single(await NoticesAsync(factory, sent.Quotation.Id));
        }
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var failing = await SentAndValidAsync(setup);
        var other = await SentAndValidAsync(setup);
        var due = await DueAsync(setup, other);
        var link = Assert.Single(await LinksOfAsync(factory, failing.Quotation.Id));
        // La marca de ese enlace falla en la base: es un fallo de un solo aviso.
        await ExecuteSqlAsync(
            factory,
            $"""
            CREATE FUNCTION quotations.fail_follow_up_mark() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                IF NEW.id = '{link.Id}' THEN
                    RAISE EXCEPTION 'forced failure';
                END IF;
                RETURN NEW;
            END $body$;
            CREATE TRIGGER fail_follow_up_mark BEFORE UPDATE ON quotations.project_approval_links
                FOR EACH ROW EXECUTE FUNCTION quotations.fail_follow_up_mark();
            """);
        var logger = new CapturingLogger();

        var published = await RunAsync(factory, due, logger);

        Assert.Equal(1, published);
        Assert.Single(await NoticesAsync(factory, other.Quotation.Id));
        Assert.Empty(await NoticesAsync(factory, failing.Quotation.Id));
        Assert.Contains(link.Id.ToString(), Assert.Single(logger.Errors), StringComparison.Ordinal);
    }

    private static QepApiFactory NewFactory(string connectionString) => new(connectionString, hostedServices: false);

    // Enviada por la API y con la vigencia lejos: sólo puede salir el aviso de «sin respuesta».
    private static async Task<Sent> SentAndValidAsync(Setup setup)
    {
        var sent = await SentToTheClientAsync(setup);
        var validUntil = DateOnly.FromDateTime(sent.Quotation.SentAt!.Value.UtcDateTime).AddDays(60);
        await SetValidUntilAsync(setup, sent.Quotation.Id, validUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return sent;
    }

    // Dos semanas después del envío ya pasaron los cinco días hábiles, con fines de semana y festivos.
    private static async Task<DateTimeOffset> DueAsync(Setup setup, Sent sent) =>
        (await LinksOfAsync(setup.Factory, sent.Quotation.Id))[^1].CreatedAt.AddDays(14);

    private static Task<int> RunAsync(QepApiFactory factory, DateTimeOffset now, CapturingLogger? logger = null) =>
        (logger is null
            ? ActivatorUtilities.CreateInstance<ProjectQuotationFollowUpWorker>(factory.Services)
            : ActivatorUtilities.CreateInstance<ProjectQuotationFollowUpWorker>(factory.Services, logger))
        .RunOnceAsync(now, Token);

    private static async Task<bool> TryMarkAsync(QepApiFactory factory, Guid tenantId, Sent sent)
    {
        var link = Assert.Single(await LinksOfAsync(factory, sent.Quotation.Id));
        await using var scope = factory.Services.CreateAsyncScope();
        var due = new ProjectFollowUpDue(
            tenantId,
            link.Id,
            sent.Quotation.Id,
            link.CreatedAt,
            DateOnly.FromDateTime(link.CreatedAt.UtcDateTime),
            ProjectFollowUpNotice.AwaitingReply);
        return await scope.ServiceProvider.GetRequiredService<IProjectQuotationFollowUpStore>()
            .TryMarkAsync(due, link.CreatedAt.AddDays(14), Token);
    }

    private static async Task<IReadOnlyList<JsonElement>> NoticesAsync(
        QepApiFactory factory, Guid quotationId, string eventName = ProjectQuotationEventNames.AwaitingReply) =>
        (await OutboxMessagesAsync(factory, eventName))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.Clone())
            .Where(payload => payload.GetProperty("quotationId").GetGuid() == quotationId)
            .ToList();

    private static async Task EditHeaderAsync(Setup setup, Guid quotationId, Guid leadId)
    {
        using var current = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotationId}");
        var version = (await ReadAsync(current, HttpStatusCode.OK)).Version;
        using var edit = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{quotationId}",
            new
            {
                name = "Otro nombre",
                clientRequest = "Otro pedido",
                leadMemberId = leadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-03-01",
            },
            ifMatch: version.ToString(CultureInfo.InvariantCulture));
        await JsonOfAsync(edit, HttpStatusCode.OK);
    }

    private static async Task WaitForTwoBlockedAsync(string connectionString)
    {
        await using var probe = new NpgsqlConnection(connectionString);
        await probe.OpenAsync(Token);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", probe);
            if ((long)(await command.ExecuteScalarAsync(Token))! >= 2)
            {
                return;
            }

            await Task.Delay(100, Token);
        }

        Assert.Fail("The two replicas never both waited for the link.");
    }

    private sealed class CapturingLogger : ILogger<ProjectQuotationFollowUpWorker>
    {
        public ConcurrentQueue<string> Errors { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors.Enqueue(formatter(state, exception));
            }
        }
    }
}
