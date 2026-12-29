using System.Reflection;
using System.Text.Json;
using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Responder y aprobar por el enlace (spec 792, §2.4 y §2.5): orden de errores, repetición y choques por la versión. El almacén de
/// estas pruebas imita lo que importa de EF: una lectura con rastreo devuelve la misma instancia hasta que se descarta lo pendiente,
/// una sin rastreo devuelve una copia, y sólo se confirma lo rastreado.
/// </summary>
public sealed class PublicProjectClientResponseHandlerTests
{
    private const string Slug = "empresa";
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 15, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ClockNow = new(2026, 12, 15, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AskingForChangesKeepsTheLinkOpenAndTheLastAnswerCounts()
    {
        var world = new World();

        var first = await world.RequestChangesAsync("Quitar la app móvil");
        var second = await world.RequestChangesAsync("Mejor dejarla");

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), Answer(first));
        Assert.Equal(("Open", "ChangesRequested", "Mejor dejarla"), Answer(second));
        Assert.Equal(ClockNow, second.ClientResponse!.At);
        Assert.Equal(QuotationStatus.Sent, world.Quotation.Status);
        Assert.True(world.Link.IsOpenFor(world.Quotation));
        Assert.Equal(
            ["El cliente pidió cambios: Quitar la app móvil", "El cliente pidió cambios: Mejor dejarla"],
            world.History.Select(entry => entry.Details));
        Assert.Equal([ProjectClientAnswer.ChangesRequested, ProjectClientAnswer.ChangesRequested], world.PublishedAnswers);
    }

    [Fact]
    public async Task RepeatingTheSameCommentLeavesOne()
    {
        var world = new World();
        await world.RequestChangesAsync("Quitar la app móvil");
        var version = world.Quotation.Version;

        var again = await world.RequestChangesAsync("  Quitar la app móvil\n ");

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), Answer(again));
        Assert.Equal(version, world.Quotation.Version);
        Assert.Single(world.History);
        Assert.Equal([ProjectClientAnswer.ChangesRequested], world.PublishedAnswers);
    }

    [Fact]
    public async Task TwoEqualCommentsAtOnceLeaveOne()
    {
        var world = new World();
        var version = world.Quotation.Version;
        world.Collide(times: 1, onLast: world.CommentFromElsewhere);

        var page = await world.RequestChangesAsync(World.CommentOfTheOtherTab);

        Assert.Equal(("Open", "ChangesRequested", World.CommentOfTheOtherTab), Answer(page));
        // La otra petición subió la versión una vez; la que chocó no escribe fila ni publica evento.
        Assert.Equal(version + 1, world.Quotation.Version);
        Assert.Empty(world.History);
        Assert.Empty(world.PublishedAnswers);
    }

    [Fact]
    public async Task AskingForChangesAgainstAnApprovalByTheLinkThatWonIs409()
    {
        var world = new World();
        world.Collide(times: 1, onLast: world.ApproveByTheLinkFromElsewhere);

        await AssertClosedAsync(() => world.RequestChangesAsync("Quitar la app móvil"));

        Assert.Equal(QuotationStatus.Approved, world.Quotation.Status);
        Assert.Null(world.Quotation.ProjectClientResponse);
        Assert.Empty(world.History);
        Assert.Empty(world.PublishedAnswers);
    }

    // La cotización vence el 2027-01-15: pasada la vigencia sin barrido sigue enviada; con el barrido queda Expired.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExpiredQuotationTakesNoAnswer(bool swept)
    {
        var world = new World(new DateTimeOffset(2027, 1, 16, 16, 0, 0, TimeSpan.Zero));
        if (swept)
        {
            world.Quotation.Expire(ClockNow);
        }

        var version = world.Quotation.Version;

        await AssertClosedAsync(() => world.RequestChangesAsync("Quitar la app móvil"));
        await AssertClosedAsync(() => world.RejectAsync("No"));

        Assert.Equal(version, world.Quotation.Version);
        Assert.Null(world.Quotation.ProjectClientResponse);
        Assert.Empty(world.History);
        Assert.Empty(world.PublishedAnswers);
    }

    [Fact]
    public async Task RejectingClosesTheLinkAndKeepsTheFirstReason()
    {
        var world = new World();

        var first = await world.RejectAsync("Muy costosa");
        var version = world.Quotation.Version;
        var again = await world.RejectAsync("Otro motivo");
        var lookup = await world.LookupAsync();

        foreach (var page in new[] { first, again, lookup })
        {
            Assert.Equal(("Rejected", "Rejected", "Muy costosa"), Answer(page));
            Assert.Null(page.Approval);
        }

        Assert.Equal((QuotationStatus.Sent, version), (world.Quotation.Status, world.Quotation.Version));
        Assert.Single(world.History);
        await AssertClosedAsync(() => world.ApproveAsync());
        await AssertClosedAsync(() => world.RequestChangesAsync("Ya no"));
        Assert.Equal([ProjectClientAnswer.Rejected], world.PublishedAnswers);
    }

    [Fact]
    public async Task ApprovingAfterAskingForChangesWins()
    {
        var world = new World();
        await world.RequestChangesAsync("Quitar la app móvil");

        var page = await world.ApproveAsync();

        Assert.Equal("Approved", page.State);
        Assert.Null(page.ClientResponse);
        Assert.Equal(QuotationStatus.Approved, world.Quotation.Status);
        Assert.Equal(2, world.History.Count);
    }

    [Fact]
    public async Task TheErrorsOfAnAnswerComeInOrder()
    {
        var world = new World();

        var invalid = await Assert.ThrowsAsync<ValidationException>(() => world.RequestChangesAsync("  "));
        Assert.Equal(["Comment"], invalid.Errors.Select(error => error.PropertyName).Distinct());
        var tooLong = await Assert.ThrowsAsync<ValidationException>(() => world.RejectAsync(new string('a', 2001)));
        Assert.Equal(["Reason"], tooLong.Errors.Select(error => error.PropertyName).Distinct());

        world.Link.Revoke(ClockNow);
        await AssertClosedAsync(() => world.RequestChangesAsync("  "));
        await AssertClosedAsync(() => world.RejectAsync(new string('a', 2001)));
        Assert.Empty(world.History);
    }

    [Theory]
    [InlineData("changes")]
    [InlineData("reject")]
    [InlineData("approve")]
    public async Task ThreeCollisionsWithTheLinkStillOpenAre412AndTwoAreRetried(string route)
    {
        var world = new World();
        Task<PublicProjectQuotationDto> ActAsync() => route switch
        {
            "changes" => world.RequestChangesAsync("Quitar la app móvil"),
            "reject" => world.RejectAsync("No"),
            _ => world.ApproveAsync()
        };

        world.Collide(times: 3);
        await Assert.ThrowsAsync<RequestConcurrencyException>(ActAsync);
        Assert.Empty(world.History);
        Assert.Empty(world.PublishedAnswers);
        Assert.Null(world.Quotation.ProjectClientResponse);
        Assert.Equal(QuotationStatus.Sent, world.Quotation.Status);

        world.Collide(times: 2);
        var page = await ActAsync();

        Assert.Equal(route switch { "changes" => "Open", "reject" => "Rejected", _ => "Approved" }, page.State);
        Assert.Single(world.History);
        ProjectClientAnswer?[] published = route switch
        {
            "changes" => [ProjectClientAnswer.ChangesRequested],
            "reject" => [ProjectClientAnswer.Rejected],
            _ => []
        };
        Assert.Equal(published, world.PublishedAnswers);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ACollisionThatClosedTheLinkIs409(int collisions)
    {
        var world = new World();
        world.Collide(collisions, onLast: () => world.Link.Revoke(ClockNow));

        await AssertClosedAsync(() => world.RequestChangesAsync("Quitar la app móvil"));

        Assert.Empty(world.History);
    }

    [Fact]
    public async Task AnApprovalThatCollidesWithACommentIsRetried()
    {
        var world = new World();
        world.Collide(times: 1, onLast: world.CommentFromElsewhere);

        var page = await world.ApproveAsync();

        Assert.Equal("Approved", page.State);
        Assert.Equal(QuotationStatus.Approved, world.Quotation.Status);
        Assert.Single(world.History);
    }

    [Fact]
    public async Task AnApprovalThatReadsTheLinkBeforeACommentStillSavesTheQuotation()
    {
        var world = new World();
        world.AfterTheNextLinkRead(world.CommentFromElsewhere);

        var page = await world.ApproveAsync();

        Assert.Equal("Approved", page.State);
        Assert.Equal(QuotationStatus.Approved, world.Quotation.Status);
        Assert.Single(world.History);
    }

    [Fact]
    public async Task ApprovingAgainstARejectionThatWonIs409()
    {
        var world = new World();
        world.Collide(times: 1, onLast: world.RejectFromElsewhere);

        await AssertClosedAsync(() => world.ApproveAsync());

        Assert.Equal(QuotationStatus.Sent, world.Quotation.Status);
        Assert.Empty(world.History);
    }

    [Fact]
    public async Task RejectingAgainstAnApprovalThatWonIs409()
    {
        var world = new World();
        world.Collide(times: 1, onLast: world.ApproveFromElsewhere);

        await AssertClosedAsync(() => world.RejectAsync("No"));

        Assert.Equal(QuotationStatus.Approved, world.Quotation.Status);
        Assert.Null(world.Quotation.ProjectClientResponse);
    }

    // Spec 813: un enlace admite 20 pedidos de cambios; el siguiente es un 409 que no escribe nada.
    [Fact]
    public async Task TheTwentyFirstChangeRequestIsRefusedAndWritesNothing()
    {
        var world = new World();
        foreach (var comment in Enumerable.Range(1, 20).Select(number => $"Cambio {number}"))
        {
            Assert.Equal("Open", (await world.RequestChangesAsync(comment)).State);
        }

        var version = world.Quotation.Version;

        await AssertLimitReachedAsync(() => world.RequestChangesAsync("Cambio 21"));
        var lookup = await world.LookupAsync();

        Assert.Equal(20, world.History.Count);
        Assert.Equal(20, world.PublishedAnswers.Count);
        Assert.Equal(version, world.Quotation.Version);
        Assert.Equal(("Open", "ChangesRequested", "Cambio 20"), Answer(lookup));
    }

    [Fact]
    public async Task AtTheLimitTheOtherErrorsKeepTheirOrder()
    {
        var world = new World();
        await FillTheLimitAsync(world, 20);
        var version = world.Quotation.Version;

        var again = await world.RequestChangesAsync("  Cambio 20\n ");

        Assert.Equal(("Open", "ChangesRequested", "Cambio 20"), Answer(again));
        Assert.Equal(version, world.Quotation.Version);
        Assert.Equal(20, world.History.Count);
        await Assert.ThrowsAsync<ValidationException>(() => world.RequestChangesAsync("  "));

        world.Link.Revoke(ClockNow);
        await AssertClosedAsync(() => world.RequestChangesAsync("Cambio 21"));
    }

    [Theory]
    [InlineData("approve", "Approved")]
    [InlineData("reject", "Rejected")]
    public async Task AtTheLimitTheClientStillDecides(string route, string state)
    {
        var world = new World();
        await FillTheLimitAsync(world, 20);

        var page = await (route == "approve" ? world.ApproveAsync() : world.RejectAsync("No"));

        Assert.Equal(state, page.State);
        Assert.Equal(21, world.History.Count);
    }

    [Fact]
    public async Task RepeatingAndCollidingDoNotSpendTheLimit()
    {
        var world = new World();
        await world.RequestChangesAsync("Quitar la app móvil");
        await world.RequestChangesAsync("Quitar la app móvil");
        Assert.Equal(1, world.Link.ChangeRequestCount);

        world.Collide(times: 2);
        await world.RequestChangesAsync("Mejor dejarla");

        Assert.Equal(2, world.Link.ChangeRequestCount);
    }

    // El lugar 20 lo gana otra petición: la que choca vuelve a decidir y ya no encuentra cupo.
    [Fact]
    public async Task TheLastPlaceIsTakenOnce()
    {
        var world = new World();
        await FillTheLimitAsync(world, 19);
        var version = world.Quotation.Version;
        world.Collide(times: 1, onLast: world.CommentFromElsewhere);

        await AssertLimitReachedAsync(() => world.RequestChangesAsync("El último"));

        Assert.Equal(20, world.Link.ChangeRequestCount);
        Assert.Equal(version + 1, world.Quotation.Version);
        Assert.Equal(19, world.History.Count);
        Assert.Equal(19, world.PublishedAnswers.Count);
    }

    // Spec 796 (R1): abrir la página deja la marca en el enlace abierto, sin tocar la cotización.
    [Fact]
    public async Task LookingUpAnOpenLinkRecordsTheView()
    {
        var world = new World();
        var version = world.Quotation.Version;

        var page = await world.LookupAsync();

        Assert.Equal("Open", page.State);
        Assert.Equal((world.Quotation.TenantId, world.Link.Id, ClockNow), Assert.Single(world.Views));
        Assert.Equal(version, world.Quotation.Version);

        await world.RequestChangesAsync("Quitar la app móvil");
        var after = await world.LookupAsync();

        Assert.Equal("Open", after.State);
        Assert.Equal(2, world.Views.Count);
    }

    // CA-1: si registrar la apertura falla, el cliente ve igual su cotización, y el log no lleva el token ni el mensaje.
    [Fact]
    public async Task IfTheViewCannotBeRecordedTheClientStillReadsTheQuotation()
    {
        var world = new World();
        var expected = JsonSerializer.Serialize(await world.LookupAsync());
        world.RecordBehavior = _ => throw new InvalidOperationException("secret detail of the database");

        var page = await world.LookupAsync();

        Assert.Equal(expected, JsonSerializer.Serialize(page));
        var entry = Assert.Single(world.Log);
        Assert.Contains(world.Link.Id.ToString(), entry, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), entry, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", entry, StringComparison.Ordinal);
        Assert.DoesNotContain(world.Token, entry, StringComparison.Ordinal);
    }

    // Una base lenta no retiene la página: el registro tiene un plazo propio.
    [Fact]
    public async Task ASlowRecordDoesNotHoldThePage()
    {
        var world = new World { RecordBehavior = token => Task.Delay(Timeout.Infinite, token) };

        var page = await world.LookupAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("Open", page.State);
    }

    [Fact]
    public async Task AClosedApprovedOrRejectedLinkRecordsNothing()
    {
        var revoked = new World();
        revoked.Link.Revoke(ClockNow);
        await AssertClosedAsync(() => revoked.LookupAsync());

        var approved = new World();
        approved.ApproveByTheLinkFromElsewhere();
        Assert.Equal("Approved", (await approved.LookupAsync()).State);

        var rejected = new World();
        rejected.RejectFromElsewhere();
        Assert.Equal("Rejected", (await rejected.LookupAsync()).State);

        Assert.All(new[] { revoked, approved, rejected }, world => Assert.Empty(world.Views));
    }

    // R4: sólo abrir la página cuenta; la vista previa, aprobar, pedir cambios y rechazar no.
    [Fact]
    public async Task PreviewingApprovingAndAnsweringRecordNothing()
    {
        var approving = new World();
        await approving.PreviewAsync();
        await approving.ApproveAsync();
        var asking = new World();
        await asking.RequestChangesAsync("Quitar la app móvil");
        var rejecting = new World();
        await rejecting.RejectAsync("No");

        Assert.All(new[] { approving, asking, rejecting }, world => Assert.Empty(world.Views));
    }

    // Spec 798: las duraciones del prototipo; la App móvil (20 días) es opcional y sólo suma si el cliente la marca.
    [Fact]
    public async Task ThePreviewAddsTheDaysOfTheChosenOptionalPhases()
    {
        var world = new World(
            durations: ProjectPricingFixtures.PrototypeDurations,
            view: new ProjectClientViewSettings(true, false, ShowSchedule: true));
        var app = world.Quotation.ProjectPlan!.Scope.Phases[4].Id;

        Assert.Equal(60, (await world.LookupAsync()).Quotation.Totals.TotalBusinessDays);
        Assert.Equal(60, (await world.PreviewAsync()).Totals.TotalBusinessDays);
        Assert.Equal(80, (await world.PreviewAsync(app)).Totals.TotalBusinessDays);
        Assert.Equal(80, (await world.ApproveAsync(app)).Quotation.Totals.TotalBusinessDays);
    }

    [Fact]
    public async Task WithTheScheduleOffThePageHasNoDuration()
    {
        var world = new World(durations: ProjectPricingFixtures.PrototypeDurations);
        var app = world.Quotation.ProjectPlan!.Scope.Phases[4].Id;

        var page = await world.LookupAsync();
        var preview = await world.PreviewAsync(app);

        Assert.All(page.Quotation.Phases, phase => Assert.Null(phase.DurationBusinessDays));
        Assert.Null(page.Quotation.Totals.TotalBusinessDays);
        Assert.Null(preview.Totals.TotalBusinessDays);
    }

    private static async Task FillTheLimitAsync(World world, int requests)
    {
        foreach (var comment in Enumerable.Range(1, requests).Select(number => $"Cambio {number}"))
        {
            await world.RequestChangesAsync(comment);
        }
    }

    private static async Task AssertLimitReachedAsync(Func<Task<PublicProjectQuotationDto>> act)
    {
        var error = await Assert.ThrowsAsync<ResourceConflictException>(act);
        Assert.Equal("quotation.approval.changes_limit_reached", error.Code);
    }

    private static (string State, string Answer, string? Comment) Answer(PublicProjectQuotationDto page) =>
        (page.State, page.ClientResponse!.Answer, page.ClientResponse.Comment);

    private static async Task AssertClosedAsync(Func<Task<PublicProjectQuotationDto>> act)
    {
        var error = await Assert.ThrowsAsync<ResourceConflictException>(act);
        Assert.Equal("quotation.approval.closed", error.Code);
    }

    /// <summary>Del repositorio sólo lo que usan estos handlers; lo demás lanza. Pública y sin sellar: <c>DispatchProxy</c> deriva de ella.</summary>
    public class RepositoryProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Handle { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handle(targetMethod!.Name, args!);
    }

    private static T Copy<T>(T source)
        where T : class =>
        (T)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(source, null)!;

    private sealed class LookupLogger : ILogger<LookupPublicProjectQuotationHandler>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add($"{formatter(state, exception)} {exception}");
    }

    /// <summary>Lo confirmado, lo rastreado y lo pendiente; los handlers reales encima.</summary>
    private sealed class World : IProjectApprovalLinkRepository, IQuotationsUnitOfWork, ITenantSlugDirectory, ITenantDirectory,
        IProjectQuotationBranding
    {
        public const string CommentOfTheOtherTab = "Otra pestaña";

        private readonly string _token = PublicLinkTokens.NewToken();
        private readonly RecordingQuotationLifecycleEventPublisher _lifecycle = new();
        private readonly LookupLogger _log = new();
        private readonly DateTimeOffset _now;
        private readonly List<QuotationHistoryEntry> _pendingHistory = [];
        private Quotation? _trackedQuotation;
        private ProjectApprovalLink? _trackedLink;
        private int _collisions;
        private Action? _onLastCollision;
        private Action? _afterLinkRead;

        public World(
            DateTimeOffset? now = null, IReadOnlyList<int?>? durations = null, ProjectClientViewSettings? view = null)
        {
            _now = now ?? ClockNow;
            Quotation = ProjectClientResponseTests.Sent(durations, view);
            Link = ProjectApprovalLink.Issue(
                Quotation.TenantId, Quotation.Id, PublicLinkTokens.HashOf(_token), Quotation.Version, IssuedAt);
        }

        public Quotation Quotation { get; private set; }

        public ProjectApprovalLink Link { get; private set; }

        public List<QuotationHistoryEntry> History { get; } = [];

        /// <summary>Las respuestas cuyo evento se confirmó: lo pedido antes de un guardado que choca se descarta, como el outbox.</summary>
        public List<ProjectClientAnswer?> PublishedAnswers { get; } = [];

        public string Token => _token;

        /// <summary>Las aperturas que se pidió registrar.</summary>
        public List<(Guid TenantId, Guid LinkId, DateTimeOffset ViewedAt)> Views { get; } = [];

        /// <summary>Lo que hace el registro antes de anotar: nada, lanzar o esperar.</summary>
        public Func<CancellationToken, Task>? RecordBehavior { get; set; }

        /// <summary>Lo que la consulta escribió en el log, con la excepción si se la adjuntaron.</summary>
        public List<string> Log => _log.Entries;

        public void Collide(int times, Action? onLast = null) => (_collisions, _onLastCollision) = (times, onLast);

        public void AfterTheNextLinkRead(Action other) => _afterLinkRead = other;

        public void CommentFromElsewhere()
        {
            var (quotation, link) = (Copy(Quotation), Copy(Link));
            quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, CommentOfTheOtherTab, link.Id, ClockNow);
            link.KeepOpenFor(quotation);
            (Quotation, Link) = (quotation, link);
        }

        public void RejectFromElsewhere()
        {
            var quotation = Copy(Quotation);
            quotation.RecordProjectClientResponse(ProjectClientAnswer.Rejected, "No", Link.Id, ClockNow);
            Quotation = quotation;
        }

        public void ApproveFromElsewhere()
        {
            var quotation = Copy(Quotation);
            quotation.ApproveProject(
                new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone, new HashSet<Guid>(),
                new MemberId(Guid.CreateVersion7()), ClockNow);
            Quotation = quotation;
        }

        public void ApproveByTheLinkFromElsewhere()
        {
            var (quotation, link) = (Copy(Quotation), Copy(Link));
            quotation.ApproveProject(
                new DateOnly(2026, 12, 15), ProjectApprovalChannel.Link, new HashSet<Guid>(), recordedBy: null, ClockNow);
            link.MarkApproved(ClockNow);
            (Quotation, Link) = (quotation, link);
        }

        // Cada petición llega con un contexto limpio, como en un scope nuevo.
        private PublicProjectApprovals NewRequest()
        {
            DiscardPendingChanges();
            return Approvals();
        }

        private PublicProjectApprovals Approvals() => new(
            new ProjectPublicResolver(new PublicTenantResolver(this, this, new FixedTenantModules(
                TenantModuleSet.FromStored(TenantModuleKeys.All)))),
            this,
            Repository(),
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                Quotation.ClientId, Quotation.TenantId, null, true, "Cliente", null, null, false, false)),
            this,
            new FixedTenantClock(_now),
            this,
            this);

        private PublicProjectClientResponses Responses(PublicProjectApprovals approvals) => new(
            approvals, Repository(), this, new NoOpQuotationAuditPublisher(), _lifecycle);

        public Task<PublicProjectQuotationDto> LookupAsync() =>
            new LookupPublicProjectQuotationHandler(NewRequest(), this, new FixedClock(_now), _log).HandleAsync(
                new LookupPublicProjectQuotationQuery(Slug, _token), CancellationToken.None);

        public Task<PublicProjectQuotationPreviewDto> PreviewAsync(params Guid[] acceptedPhaseIds) =>
            new PreviewPublicProjectQuotationHandler(NewRequest(), new PreviewPublicProjectQuotationValidator())
                .HandleAsync(new PreviewPublicProjectQuotationQuery(Slug, _token, acceptedPhaseIds), CancellationToken.None);

        public Task<PublicProjectQuotationDto> RequestChangesAsync(string? comment) =>
            new RequestPublicProjectQuotationChangesHandler(Responses(NewRequest()), new RequestPublicProjectQuotationChangesValidator())
                .HandleAsync(new RequestPublicProjectQuotationChangesCommand(Slug, _token, comment), CancellationToken.None);

        public Task<PublicProjectQuotationDto> RejectAsync(string? reason) =>
            new RejectPublicProjectQuotationHandler(Responses(NewRequest()), new RejectPublicProjectQuotationValidator())
                .HandleAsync(new RejectPublicProjectQuotationCommand(Slug, _token, reason), CancellationToken.None);

        public Task<PublicProjectQuotationDto> ApproveAsync(params Guid[] acceptedPhaseIds) =>
            new ApprovePublicProjectQuotationHandler(
                    NewRequest(), Repository(), this, new NoOpQuotationAuditPublisher(),
                    _lifecycle, new ApprovePublicProjectQuotationValidator())
                .HandleAsync(new ApprovePublicProjectQuotationCommand(Slug, _token, acceptedPhaseIds), CancellationToken.None);

        private IQuotationRepository Repository()
        {
            var proxy = DispatchProxy.Create<IQuotationRepository, RepositoryProxy>();
            ((RepositoryProxy)(object)proxy).Handle = (method, arguments) =>
            {
                switch (method)
                {
                    case nameof(IQuotationRepository.FindAsync):
                        return Task.FromResult<Quotation?>(_trackedQuotation ??= Copy(Quotation));
                    case nameof(IQuotationRepository.FindUntrackedAsync):
                        return Task.FromResult<Quotation?>(Copy(Quotation));
                    case nameof(IQuotationRepository.AddHistoryEntry):
                        _pendingHistory.Add((QuotationHistoryEntry)arguments[0]!);
                        return null;
                    default:
                        throw new NotSupportedException(method);
                }
            };
            return proxy;
        }

        Task<ProjectApprovalLink?> IProjectApprovalLinkRepository.FindByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
            ReadLink(_trackedLink ??= Copy(Link), tokenHash);

        Task<ProjectApprovalLink?> IProjectApprovalLinkRepository.FindUntrackedByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
            ReadLink(Copy(Link), tokenHash);

        private Task<ProjectApprovalLink?> ReadLink(ProjectApprovalLink read, byte[] tokenHash)
        {
            var other = _afterLinkRead;
            _afterLinkRead = null;
            other?.Invoke();
            return Task.FromResult(read.TokenHash.SequenceEqual(tokenHash) ? read : null);
        }

        Task<IReadOnlyList<ProjectApprovalLink>> IProjectApprovalLinkRepository.ListUnrevokedAsync(
            Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        void IProjectApprovalLinkRepository.Add(ProjectApprovalLink link) => throw new NotSupportedException();

        Task IProjectApprovalLinkRepository.RevokeAsync(
            Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();

        async Task IProjectApprovalLinkRepository.RecordViewAsync(
            Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken)
        {
            if (RecordBehavior is { } behavior)
            {
                await behavior(cancellationToken);
            }

            Views.Add((tenantId, linkId, viewedAt));
        }

        Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> IProjectApprovalLinkRepository.ListViewsAsync(
            Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_collisions > 0)
            {
                if (--_collisions == 0)
                {
                    _onLastCollision?.Invoke();
                }

                throw new RequestConcurrencyException("concurrency.conflict", "Collision.");
            }

            Quotation = _trackedQuotation ?? Quotation;
            Link = _trackedLink ?? Link;
            History.AddRange(_pendingHistory);
            PublishedAnswers.AddRange(_lifecycle.ProjectClientResponses.Select(published => published.Answer));
            DiscardPendingChanges();
            return Task.FromResult(1);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void DiscardPendingChanges()
        {
            (_trackedQuotation, _trackedLink) = (null, null);
            _pendingHistory.Clear();
            _lifecycle.ProjectClientResponses.Clear();
        }

        public Task<TenantId?> FindIdBySlugAsync(string normalizedSlug, CancellationToken cancellationToken) =>
            Task.FromResult<TenantId?>(new TenantId(Quotation.TenantId));

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantRegionalSettings?>(new("America/Bogota", "dd/MM/yyyy", "COP", TenantNumberFormats.CommaDecimal));

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>(Slug);

        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("Empresa");

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(null);

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantStatus?>(TenantStatus.Active);

        public Task<string?> LogoUrlAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
