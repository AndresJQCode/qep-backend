using System.Globalization;
using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Expiration;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El cliente pide cambios o rechaza desde el enlace (spec 792), contra Postgres real: las rutas, las carreras con su orden
/// provocado, los enlaces cerrados, el cupo y los logs. Las carreras decoran la unidad de trabajo y el repositorio reales del host
/// derivado; las demás peticiones van al host sin decorar, sobre la misma base.
/// </summary>
public sealed class PublicProjectClientResponseApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string RespondedEvent = "quotations.project-quotation.client-responded.v1";
    private const string ChangesAudit = "quotation.project.client_changes_requested";
    private const string RejectedAudit = "quotation.project.client_rejected";

    private static readonly System.Net.IPAddress IngressNode = System.Net.IPAddress.Parse("10.50.0.21");

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static Task<HttpResponseMessage> ChangesAsync(HttpClient client, string slug, string? token, string? comment) =>
        PublicPostAsync(client, slug, "request-changes", new { token, comment });

    private static Task<HttpResponseMessage> RejectAsync(HttpClient client, string slug, string? token, string? reason = null) =>
        PublicPostAsync(client, slug, "reject", new { token, reason });

    private static async Task<JsonElement> PageAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        using var response = await request;
        await ProblemAsync(response, status, code);
    }

    private static Task ExpectClosedAsync(Task<HttpResponseMessage> request) =>
        ExpectAsync(request, HttpStatusCode.Conflict, "quotation.approval.closed");

    private static (string? State, string? Answer, string? Comment) AnswerOf(JsonElement page)
    {
        var response = page.GetProperty("clientResponse");
        return (page.GetProperty("state").GetString(), response.GetProperty("answer").GetString(), response.GetProperty("comment").GetString());
    }

    // R1: queda enviada y abierta, vale la última respuesta y el historial conserva las dos completas.
    [Fact]
    public async Task AskingForChangesKeepsTheLinkOpenAndTheLastAnswerCounts()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        var longComment = new string('a', 2000);

        var first = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));
        var second = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, longComment));
        var lookup = await PageAsync(LookupAsync(client, sent.Slug, sent.Token));

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), AnswerOf(first));
        Assert.NotEqual(default, first.GetProperty("clientResponse").GetProperty("at").GetDateTimeOffset());
        Assert.Equal(("Open", "ChangesRequested", longComment), AnswerOf(second));
        Assert.Equal(("Open", "ChangesRequested", longComment), AnswerOf(lookup));
        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 2), (stored.Status, stored.Version));
        Assert.Equal(
            [$"El cliente pidió cambios: Quitar la app móvil", $"El cliente pidió cambios: {longComment}"],
            (await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id)).TakeLast(2));
        var events = await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id);
        Assert.Equal(2, events.Count);
        Assert.All(events, message => Assert.Equal("ChangesRequested", message.GetProperty("answer").GetString()));
        var audits = await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, ChangesAudit);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit => Assert.Equal("System", audit.GetProperty("actorType").GetString()));
        Assert.All(
            events.Concat(audits), message => Assert.DoesNotContain("app m", message.GetRawText(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepeatingTheSameCommentLeavesOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));

        var again = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "  Quitar la app móvil\n "));

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), AnswerOf(again));
        Assert.Equal(sent.Quotation.Version + 1, (await StoredAsync(setup.Factory, sent.Quotation.Id)).Version);
        Assert.Single(await HistoryOfAsync(setup.Factory, sent.Quotation.Id), entry => entry == "ClientChangesRequested");
        Assert.Single(await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, ChangesAudit));
    }

    // R2: rechazar cierra el enlace sin crear un estado; por él se sigue viendo la respuesta, en sólo lectura.
    [Fact]
    public async Task RejectingClosesTheLinkAndStillShowsTheAnswer()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        var rejected = await PageAsync(RejectAsync(client, sent.Slug, sent.Token, "Muy costosa"));
        var lookup = await PageAsync(LookupAsync(client, sent.Slug, sent.Token));
        var again = await PageAsync(RejectAsync(client, sent.Slug, sent.Token, "Otro motivo"));

        foreach (var page in new[] { rejected, lookup, again })
        {
            Assert.Equal(("Rejected", "Rejected", "Muy costosa"), AnswerOf(page));
            Assert.Equal(JsonValueKind.Null, page.GetProperty("approval").ValueKind);
        }

        await ExpectClosedAsync(PublicApproveAsync(client, sent.Slug, sent.Token));
        await ExpectClosedAsync(PublicPreviewAsync(client, sent.Slug, sent.Token));
        await ExpectClosedAsync(ChangesAsync(client, sent.Slug, sent.Token, "Ya no"));
        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 1), (stored.Status, stored.Version));
        Assert.Equal(
            "El cliente rechazó la cotización: Muy costosa", (await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id))[^1]);
        Assert.Single(await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, RejectedAudit));

        var withoutReason = await SentToTheClientAsync(setup);
        var page2 = await PageAsync(RejectAsync(client, withoutReason.Slug, withoutReason.Token, "   "));
        Assert.Equal(("Rejected", "Rejected", (string?)null), AnswerOf(page2));
    }

    // R4: aprobar después de pedir cambios gana.
    [Fact]
    public async Task ApprovingAfterAskingForChangesWins()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));

        var approved = await PageAsync(PublicApproveAsync(client, sent.Slug, sent.Token));

        Assert.Equal("Approved", approved.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, approved.GetProperty("clientResponse").ValueKind);
        Assert.Contains(
            "El cliente pidió cambios: Quitar la app móvil", await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id));
    }

    // Quien pide que entre algo más justo antes de un guardado, o entre las dos lecturas del enlace y la cotización.
    private sealed class Collisions
    {
        private Func<Task>? _beforeSave;
        private Func<Task>? _afterLinkRead;
        private int _pending;
        private string _sql = string.Empty;

        public void BeforeSave(Func<Task> other) => Volatile.Write(ref _beforeSave, other);

        public void AfterLinkRead(Func<Task> other) => Volatile.Write(ref _afterLinkRead, other);

        // Como un comentario de otra pestaña: la cotización cambia de versión y el enlace la sigue.
        public void LeavingTheLinkOpen(Guid quotationId, int times) =>
            Arm(
                $"UPDATE quotations.quotations SET version = version + 1 WHERE id = '{quotationId}'; "
                + $"UPDATE quotations.project_approval_links SET quotation_version = quotation_version + 1 WHERE quotation_id = '{quotationId}'",
                times);

        // Como una edición: cambia la versión y el enlace queda atrás.
        public void ClosingTheLink(Guid quotationId) =>
            Arm($"UPDATE quotations.quotations SET version = version + 1 WHERE id = '{quotationId}'", 1);

        private void Arm(string sql, int times)
        {
            _sql = sql;
            Volatile.Write(ref _pending, times);
        }

        public async Task BeforeSaveAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            // Se suelta antes de llamarla: esa petición también puede guardar por aquí.
            if (Interlocked.Exchange(ref _beforeSave, null) is { } other)
            {
                await other();
                return;
            }

            if (Interlocked.Decrement(ref _pending) < 0)
            {
                return;
            }

            await using var connection = new NpgsqlConnection(
                services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(_sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public async Task AfterLinkReadAsync()
        {
            if (Interlocked.Exchange(ref _afterLinkRead, null) is { } other)
            {
                await other();
            }
        }
    }

    private sealed class CollidingUnitOfWork(IQuotationsUnitOfWork inner, Collisions collisions, IServiceProvider services)
        : IQuotationsUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await collisions.BeforeSaveAsync(services, cancellationToken);
            return await inner.SaveChangesAsync(cancellationToken);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            inner.BeginTransactionAsync(cancellationToken);

        public void DiscardPendingChanges() => inner.DiscardPendingChanges();
    }

    private sealed class InterleavedLinkRepository(IProjectApprovalLinkRepository inner, Collisions collisions)
        : IProjectApprovalLinkRepository
    {
        public async Task<ProjectApprovalLink?> FindByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken)
        {
            var link = await inner.FindByTokenHashAsync(tenantId, tokenHash, cancellationToken);
            await collisions.AfterLinkReadAsync();
            return link;
        }

        public Task<ProjectApprovalLink?> FindUntrackedByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
            inner.FindUntrackedByTokenHashAsync(tenantId, tokenHash, cancellationToken);

        public Task<IReadOnlyList<ProjectApprovalLink>> ListUnrevokedAsync(
            Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
            inner.ListUnrevokedAsync(tenantId, quotationId, cancellationToken);

        public void Add(ProjectApprovalLink link) => inner.Add(link);

        public Task RevokeAsync(Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.RevokeAsync(tenantId, linkId, now, cancellationToken);
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var real = services.Single(service => service.ServiceType == typeof(T)).ImplementationType!;
        services.RemoveAll<T>();
        services.AddScoped<T>(provider => wrap((T)ActivatorUtilities.CreateInstance(provider, real), provider));
    }

    // Una base propia con el host sin decorar y otro derivado sobre ella, el de las carreras.
    private sealed class Race : IAsyncDisposable
    {
        private readonly TestDatabase _database;

        private Race(TestDatabase database, QepApiFactory factory)
        {
            _database = database;
            Factory = factory;
            Colliding = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                Decorate<IQuotationsUnitOfWork>(services, (inner, provider) => new CollidingUnitOfWork(inner, Collisions, provider));
                Decorate<IProjectApprovalLinkRepository>(services, (inner, _) => new InterleavedLinkRepository(inner, Collisions));
            }));
        }

        public Collisions Collisions { get; } = new();

        public QepApiFactory Factory { get; }

        public WebApplicationFactory<Program> Colliding { get; }

        public static async Task<Race> StartAsync()
        {
            var database = await StartDatabaseAsync();
            return new Race(database, new QepApiFactory(database.GetConnectionString()));
        }

        public async ValueTask DisposeAsync()
        {
            await Colliding.DisposeAsync();
            await Factory.DisposeAsync();
            await _database.DisposeAsync();
        }
    }

    private static HttpClient VisitorOf(WebApplicationFactory<Program> factory, bool withClientHeader = true)
    {
        var client = new HttpClient(factory.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = factory.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", NextIp());
        if (withClientHeader)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");
        }

        return client;
    }

    private static HttpClient ManagerOf(WebApplicationFactory<Program> factory, Setup setup)
    {
        var manager = factory.CreateClient();
        foreach (var header in setup.Manager.DefaultRequestHeaders)
        {
            manager.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        return manager;
    }

    private static Task<HttpResponseMessage> ManualApproveAsync(HttpClient manager, Setup setup, ProjectQuotationDto quotation) =>
        SendAsync(
            manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/approve",
            new { approvedOn = InDays(0), channel = "Phone", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public async Task AnApprovalThatCollidesWithACommentIsRetried()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        race.Collisions.BeforeSave(async () => await PageAsync(ChangesAsync(other, sent.Slug, sent.Token, "Otra pestaña")));

        var page = await PageAsync(PublicApproveAsync(colliding, sent.Slug, sent.Token));

        Assert.Equal("Approved", page.GetProperty("state").GetString());
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, sent.Quotation.Id)).Status);
        Assert.Single(await EventsOfAsync(race.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Single(await HistoryOfAsync(race.Factory, sent.Quotation.Id), entry => entry == "Approved");
    }

    [Fact]
    public async Task AnApprovalThatReadsTheLinkBeforeACommentStillSavesTheQuotation()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        race.Collisions.AfterLinkRead(async () => await PageAsync(ChangesAsync(other, sent.Slug, sent.Token, "Otra pestaña")));

        var page = await PageAsync(PublicApproveAsync(colliding, sent.Slug, sent.Token));

        Assert.Equal("Approved", page.GetProperty("state").GetString());
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, sent.Quotation.Id)).Status);
    }

    [Theory]
    [InlineData("request-changes")]
    [InlineData("approve")]
    public async Task ThreeCollisionsWithTheLinkStillOpenAre412(string route)
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        Task<HttpResponseMessage> ActAsync() => route == "approve"
            ? PublicApproveAsync(colliding, sent.Slug, sent.Token)
            : ChangesAsync(colliding, sent.Slug, sent.Token, "Quitar la app móvil");

        race.Collisions.LeavingTheLinkOpen(sent.Quotation.Id, times: 3);
        await ExpectAsync(ActAsync(), HttpStatusCode.PreconditionFailed, "concurrency.conflict");

        var untouched = await StoredAsync(race.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 3), (untouched.Status, untouched.Version));
        Assert.Null(untouched.ProjectClientResponse);
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent"], await HistoryOfAsync(race.Factory, sent.Quotation.Id));
        Assert.Empty(await EventsOfAsync(race.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Empty(await EventsOfAsync(race.Factory, RespondedEvent, sent.Quotation.Id));

        race.Collisions.LeavingTheLinkOpen(sent.Quotation.Id, times: 2);
        var page = await PageAsync(ActAsync());

        Assert.Equal(route == "approve" ? "Approved" : "Open", page.GetProperty("state").GetString());
        Assert.Equal(sent.Quotation.Version + 6, (await StoredAsync(race.Factory, sent.Quotation.Id)).Version);

        var closed = await SentToTheClientAsync(setup);
        race.Collisions.ClosingTheLink(closed.Quotation.Id);
        await ExpectClosedAsync(route == "approve"
            ? PublicApproveAsync(colliding, closed.Slug, closed.Token)
            : ChangesAsync(colliding, closed.Slug, closed.Token, "Quitar la app móvil"));
    }

    // CA-2: a la vez queda una sola respuesta final.
    [Fact]
    public async Task ApprovingAndRejectingAtOnceLeavesOne()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;

        var atOnce = await SentToTheClientAsync(setup);
        using var one = PublicClient(race.Factory);
        using var two = PublicClient(race.Factory);
        var both = await Task.WhenAll(
            PublicApproveAsync(one, atOnce.Slug, atOnce.Token), RejectAsync(two, atOnce.Slug, atOnce.Token));
        try
        {
            Assert.Single(both, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(both, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in both)
            {
                response.Dispose();
            }
        }

        await AssertOneFinalAnswerAsync(race.Factory, atOnce.Quotation.Id);

        // Gana aprobar: el rechazo ya había leído y choca.
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        var approveWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(
            async () => await PageAsync(PublicApproveAsync(other, approveWins.Slug, approveWins.Token)));
        await ExpectClosedAsync(RejectAsync(colliding, approveWins.Slug, approveWins.Token));
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, approveWins.Quotation.Id)).Status);
        await AssertOneFinalAnswerAsync(race.Factory, approveWins.Quotation.Id);

        // Gana rechazar.
        var rejectWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(async () => await PageAsync(RejectAsync(other, rejectWins.Slug, rejectWins.Token)));
        await ExpectClosedAsync(PublicApproveAsync(colliding, rejectWins.Slug, rejectWins.Token));
        Assert.Equal(QuotationStatus.Sent, (await StoredAsync(race.Factory, rejectWins.Quotation.Id)).Status);
        await AssertOneFinalAnswerAsync(race.Factory, rejectWins.Quotation.Id);

        // Contra la aprobación a mano: la página pierde con 409 y la consola con 412.
        var manualWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(async () =>
        {
            using var manual = await ManualApproveAsync(setup.Manager, setup, manualWins.Quotation);
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        });
        await ExpectClosedAsync(RejectAsync(colliding, manualWins.Slug, manualWins.Token));
        await AssertOneFinalAnswerAsync(race.Factory, manualWins.Quotation.Id);

        var pageWins = await SentToTheClientAsync(setup);
        using var collidingManager = ManagerOf(race.Colliding, setup);
        race.Collisions.BeforeSave(async () => await PageAsync(RejectAsync(other, pageWins.Slug, pageWins.Token)));
        await ExpectAsync(
            ManualApproveAsync(collidingManager, setup, pageWins.Quotation), HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        await AssertOneFinalAnswerAsync(race.Factory, pageWins.Quotation.Id);
    }

    // O quedó aprobada sin respuesta vigente, o enviada con el rechazo vigente; y un solo evento entre los dos.
    private static async Task AssertOneFinalAnswerAsync(QepApiFactory factory, Guid quotationId)
    {
        var stored = await StoredAsync(factory, quotationId);
        var approved = stored.ProjectApproval is not null;
        var rejected = stored.ActiveProjectClientResponse() is { Answer: ProjectClientAnswer.Rejected };
        Assert.True(approved ^ rejected, $"approved: {approved}, rejected: {rejected}");
        var events = (await EventsOfAsync(factory, ApprovedEvent, quotationId)).Count
                     + (await EventsOfAsync(factory, RespondedEvent, quotationId)).Count;
        Assert.Equal(1, events);
    }
}
