using System.Reflection;
using BuildingBlocks.Application;
using FluentValidation;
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
        Assert.Null(world.Quotation.ProjectClientResponse);
        Assert.Equal(QuotationStatus.Sent, world.Quotation.Status);

        world.Collide(times: 2);
        var page = await ActAsync();

        Assert.Equal(route switch { "changes" => "Open", "reject" => "Rejected", _ => "Approved" }, page.State);
        Assert.Single(world.History);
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

    /// <summary>Lo confirmado, lo rastreado y lo pendiente; los handlers reales encima.</summary>
    private sealed class World : IProjectApprovalLinkRepository, IQuotationsUnitOfWork, ITenantSlugDirectory, ITenantDirectory,
        IProjectQuotationBranding
    {
        private readonly string _token = PublicLinkTokens.NewToken();
        private readonly List<QuotationHistoryEntry> _pendingHistory = [];
        private Quotation? _trackedQuotation;
        private ProjectApprovalLink? _trackedLink;
        private int _collisions;
        private Action? _onLastCollision;
        private Action? _afterLinkRead;

        public World()
        {
            Quotation = ProjectClientResponseTests.Sent();
            Link = ProjectApprovalLink.Issue(
                Quotation.TenantId, Quotation.Id, PublicLinkTokens.HashOf(_token), Quotation.Version, IssuedAt);
        }

        public Quotation Quotation { get; private set; }

        public ProjectApprovalLink Link { get; private set; }

        public List<QuotationHistoryEntry> History { get; } = [];

        public void Collide(int times, Action? onLast = null) => (_collisions, _onLastCollision) = (times, onLast);

        public void AfterTheNextLinkRead(Action other) => _afterLinkRead = other;

        public void CommentFromElsewhere()
        {
            var (quotation, link) = (Copy(Quotation), Copy(Link));
            quotation.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Otra pestaña", link.Id, ClockNow);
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
            new FixedTenantClock(ClockNow),
            this,
            this);

        private PublicProjectClientResponses Responses(PublicProjectApprovals approvals) => new(
            approvals, Repository(), this, new NoOpQuotationAuditPublisher(), new RecordingQuotationLifecycleEventPublisher());

        public Task<PublicProjectQuotationDto> LookupAsync() =>
            new LookupPublicProjectQuotationHandler(NewRequest()).HandleAsync(
                new LookupPublicProjectQuotationQuery(Slug, _token), CancellationToken.None);

        public Task<PublicProjectQuotationDto> RequestChangesAsync(string? comment) =>
            new RequestPublicProjectQuotationChangesHandler(Responses(NewRequest()), new RequestPublicProjectQuotationChangesValidator())
                .HandleAsync(new RequestPublicProjectQuotationChangesCommand(Slug, _token, comment), CancellationToken.None);

        public Task<PublicProjectQuotationDto> RejectAsync(string? reason) =>
            new RejectPublicProjectQuotationHandler(Responses(NewRequest()), new RejectPublicProjectQuotationValidator())
                .HandleAsync(new RejectPublicProjectQuotationCommand(Slug, _token, reason), CancellationToken.None);

        public Task<PublicProjectQuotationDto> ApproveAsync() =>
            new ApprovePublicProjectQuotationHandler(
                    NewRequest(), Repository(), this, new NoOpQuotationAuditPublisher(),
                    new RecordingQuotationLifecycleEventPublisher(), new ApprovePublicProjectQuotationValidator())
                .HandleAsync(new ApprovePublicProjectQuotationCommand(Slug, _token, []), CancellationToken.None);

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
            DiscardPendingChanges();
            return Task.FromResult(1);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void DiscardPendingChanges()
        {
            (_trackedQuotation, _trackedLink) = (null, null);
            _pendingHistory.Clear();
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
