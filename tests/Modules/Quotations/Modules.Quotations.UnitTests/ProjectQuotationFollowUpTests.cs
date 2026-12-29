using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El seguimiento de una cotización de proyecto enviada (spec 796, R2 y R3): los plazos de cada aviso, quién sigue esperando al
/// cliente, qué vence hoy en la zona de la empresa y que sólo quien marca publica.
/// </summary>
public sealed class ProjectQuotationFollowUpTests
{
    private static readonly MemberId Lead = new(Guid.CreateVersion7());

    [Theory]
    [InlineData("2026-12-20", "2026-12-17")]
    [InlineData("2026-12-07", "2026-12-05")]
    [InlineData("2026-12-05", "2026-12-05")]
    [InlineData("2026-12-04", "2026-12-05")]
    public void TheExpiringNoticeIsThreeDaysBeforeButNeverTheDayOfTheSend(string validUntil, string due) =>
        Assert.Equal(
            DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture),
            ProjectQuotationFollowUp.ExpiringDueOn(
                new DateOnly(2026, 12, 4), DateOnly.Parse(validUntil, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void OnlyASentUnansweredAndValidQuotationWaitsForTheClient()
    {
        var sent = ProjectClientResponseTests.Sent();
        var validUntil = sent.ValidUntil!.Value;
        var today = validUntil.AddDays(-10);
        var at = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

        Assert.True(sent.IsWaitingForClient(today));
        Assert.True(sent.IsWaitingForClient(validUntil));
        Assert.False(sent.IsWaitingForClient(validUntil.AddDays(1)));

        var asked = ProjectClientResponseTests.Sent();
        asked.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Quitar la app", Guid.CreateVersion7(), at);
        Assert.False(asked.IsWaitingForClient(today));

        var rejected = ProjectClientResponseTests.Sent();
        rejected.RecordProjectClientResponse(ProjectClientAnswer.Rejected, null, Guid.CreateVersion7(), at);
        Assert.False(rejected.IsWaitingForClient(today));

        var approved = ProjectClientResponseTests.Sent();
        approved.ApproveProject(new DateOnly(2026, 12, 16), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, at);
        Assert.False(approved.IsWaitingForClient(today));

        var voided = ProjectClientResponseTests.Sent();
        voided.Void(Lead, at);
        Assert.False(voided.IsWaitingForClient(today));

        // El correo rechazado devuelve la cotización a borrador.
        var draft = ProjectClientResponseTests.Sent();
        draft.RevertProjectSend(new ProjectSendUndo(QuotationStatus.Draft, null), at);
        Assert.False(draft.IsWaitingForClient(today));

        var withoutValidity = ProjectClientResponseTests.Sent();
        typeof(Quotation).GetProperty(nameof(Quotation.ValidUntil))!.SetValue(withoutValidity, null);
        Assert.True(withoutValidity.IsWaitingForClient(validUntil.AddYears(1)));
    }

    // La empresa está en America/Bogota (UTC-5): enviada el viernes 12-04, el quinto día hábil es el lunes 12-14.
    private static readonly DateTimeOffset SentFriday = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Fact]
    public async Task TheDayIsTheOneOfTheCompany()
    {
        var candidate = Candidate(SentFriday, validUntil: null);

        Assert.Empty(await DueAsync(new DateTimeOffset(2026, 12, 14, 4, 59, 0, TimeSpan.Zero), candidate));
        var due = Assert.Single(await DueAsync(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero), candidate));

        Assert.Equal(
            new ProjectFollowUpDue(
                Tenant, candidate.LinkId, candidate.QuotationId, candidate.SentAt, new DateOnly(2026, 12, 14),
                ProjectFollowUpNotice.AwaitingReply),
            due);

        // Un envío a las 02:00Z del sábado todavía es viernes en Bogotá: cuenta desde el viernes.
        var night = Candidate(new DateTimeOffset(2026, 12, 5, 2, 0, 0, TimeSpan.Zero), validUntil: null);
        var calendar = new WeekendCalendar();
        Assert.Single(await DueAsync(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero), calendar, night));
        Assert.Equal([new DateOnly(2026, 12, 4)], calendar.Requested);
    }

    [Fact]
    public async Task ADayWithTheProcessOffIsRecovered()
    {
        var candidate = Candidate(SentFriday, new DateOnly(2026, 12, 30));

        var due = Assert.Single(await DueAsync(At(2026, 12, 17), candidate));

        Assert.Equal((ProjectFollowUpNotice.AwaitingReply, new DateOnly(2026, 12, 17)), (due.Notice, due.Today));
    }

    [Fact]
    public async Task BothNoticesCanFallOnTheSameDay()
    {
        var candidate = Candidate(SentFriday, new DateOnly(2026, 12, 17));

        var due = await DueAsync(At(2026, 12, 14), candidate);

        Assert.Equal(
            [ProjectFollowUpNotice.AwaitingReply, ProjectFollowUpNotice.Expiring], due.Select(notice => notice.Notice));
    }

    [Fact]
    public async Task ANoticeAlreadySentIsNotDueAgain()
    {
        var replied = Candidate(SentFriday, new DateOnly(2026, 12, 17)) with { AwaitingReplyPending = false };
        var expiring = Candidate(SentFriday, new DateOnly(2026, 12, 17)) with { ExpiringPending = false };
        var calendar = new WeekendCalendar();

        var due = await DueAsync(At(2026, 12, 14), calendar, replied, expiring);

        Assert.Equal(
            [(replied.LinkId, ProjectFollowUpNotice.Expiring), (expiring.LinkId, ProjectFollowUpNotice.AwaitingReply)],
            due.Select(notice => (notice.LinkId, notice.Notice)));

        // Sin fechas por avisar no se pregunta el calendario.
        var silent = new WeekendCalendar();
        await DueAsync(At(2026, 12, 14), silent, replied);
        Assert.Equal(0, silent.Calls);
    }

    [Fact]
    public async Task WithoutAValidityOnlyTheReplyIsDue()
    {
        var due = await DueAsync(At(2027, 3, 1), Candidate(SentFriday, validUntil: null));

        Assert.Equal(ProjectFollowUpNotice.AwaitingReply, Assert.Single(due).Notice);
    }

    [Fact]
    public async Task PastItsValidityNothingIsDue()
    {
        var calendar = new WeekendCalendar();

        Assert.Empty(await DueAsync(At(2026, 12, 18), calendar, Candidate(SentFriday, new DateOnly(2026, 12, 17))));
        Assert.Equal(0, calendar.Calls);
        // Vence el mismo día del envío: al siguiente ya pasó y no sale ningún aviso.
        Assert.Empty(await DueAsync(At(2026, 12, 4), Candidate(SentFriday, new DateOnly(2026, 12, 4))));
        Assert.Empty(await DueAsync(At(2026, 12, 5), Candidate(SentFriday, new DateOnly(2026, 12, 4))));
    }

    [Fact]
    public async Task OnlyTheOneThatMarksPublishes()
    {
        var quotation = ProjectClientResponseTests.Sent();
        var world = new NotifierWorld(quotation, true, false);
        var due = world.Due(ProjectFollowUpNotice.AwaitingReply);

        Assert.True(await world.NotifyAsync(due));
        Assert.False(await world.NotifyAsync(due));

        Assert.Equal(
            [(ProjectFollowUpNotice.AwaitingReply, quotation.Id.Value, due.LinkId, quotation.AdvisorId)],
            world.Publisher.FollowUps);
        Assert.Equal((1, 1), (world.Saves, world.Commits));
    }

    [Fact]
    public async Task AQuotationThatStoppedWaitingIsNotNotified()
    {
        var approved = ProjectClientResponseTests.Sent();
        approved.ApproveProject(
            new DateOnly(2026, 12, 16), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, At(2026, 12, 16));
        var world = new NotifierWorld(approved, true);

        Assert.False(await world.NotifyAsync(world.Due(ProjectFollowUpNotice.Expiring)));

        Assert.Empty(world.Publisher.FollowUps);
        Assert.Equal((0, 0), (world.Saves, world.Commits));
    }

    [Fact]
    public async Task TheNoticeGoesToTheCurrentLead()
    {
        var quotation = ProjectClientResponseTests.Sent();
        var newLead = new MemberId(Guid.CreateVersion7());
        typeof(Quotation).GetProperty(nameof(Quotation.AdvisorId))!.SetValue(quotation, newLead);
        var world = new NotifierWorld(quotation, true);

        Assert.True(await world.NotifyAsync(world.Due(ProjectFollowUpNotice.Expiring)));

        var published = Assert.Single(world.Publisher.FollowUps);
        Assert.Equal((ProjectFollowUpNotice.Expiring, newLead), (published.Notice, published.LeadId));
    }

    /// <summary>El notificador sobre una cotización y un almacén que responde en orden quién gana la marca.</summary>
    private sealed class NotifierWorld(Quotation quotation, params bool[] marks)
        : IProjectQuotationFollowUpStore, IQuotationsUnitOfWork, IQuotationsTransaction
    {
        private readonly Queue<bool> _marks = new(marks);

        public RecordingQuotationLifecycleEventPublisher Publisher { get; } = new();

        public int Saves { get; private set; }

        public int Commits { get; private set; }

        public ProjectFollowUpDue Due(ProjectFollowUpNotice notice) => new(
            quotation.TenantId, Guid.CreateVersion7(), quotation.Id.Value, quotation.SentAt!.Value, new DateOnly(2026, 12, 22), notice);

        public Task<bool> NotifyAsync(ProjectFollowUpDue due) =>
            new ProjectQuotationFollowUpNotifier(this, new StubQuotationRepository(quotation), Publisher, this)
                .NotifyAsync(due, At(2026, 12, 22), CancellationToken.None);

        public Task<bool> TryMarkAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(_marks.Dequeue());

        public Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ProjectFollowUpCandidate>> ListCandidatesAsync(
            Guid tenantId, Guid? afterLinkId, int take, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(1);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IQuotationsTransaction>(this);

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void DiscardPendingChanges()
        {
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Commits++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 17, 0, 0, TimeSpan.Zero);

    private static ProjectFollowUpCandidate Candidate(DateTimeOffset sentAt, DateOnly? validUntil) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), sentAt, validUntil, AwaitingReplyPending: true, ExpiringPending: true);

    private static Task<IReadOnlyList<ProjectFollowUpDue>> DueAsync(DateTimeOffset now, params ProjectFollowUpCandidate[] page) =>
        DueAsync(now, new WeekendCalendar(), page);

    private static Task<IReadOnlyList<ProjectFollowUpDue>> DueAsync(
        DateTimeOffset now, WeekendCalendar calendar, params ProjectFollowUpCandidate[] page) =>
        new ProjectQuotationFollowUpReader(new FixedTenantClock(now), calendar)
            .ListDueAsync(Tenant, now, page, CancellationToken.None);

    /// <summary>Lunes a viernes, sin el festivo del 8 de diciembre. Anota cuántas veces se le pregunta y por qué fechas.</summary>
    private sealed class WeekendCalendar : IQuotationsBusinessCalendar
    {
        public int Calls { get; private set; }

        public List<DateOnly> Requested { get; } = [];

        public Task<IReadOnlyDictionary<DateOnly, DateOnly>> AddBusinessDaysAsync(
            Guid tenantId, IReadOnlyCollection<DateOnly> from, int days, CancellationToken cancellationToken)
        {
            Calls++;
            Requested.AddRange(from);
            IReadOnlyDictionary<DateOnly, DateOnly> due = from.Distinct().ToDictionary(date => date, date => Add(date, days));
            return Task.FromResult(due);
        }

        private static DateOnly Add(DateOnly day, int days)
        {
            while (days > 0)
            {
                day = day.AddDays(1);
                if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && day != new DateOnly(2026, 12, 8))
                {
                    days--;
                }
            }

            return day;
        }
    }
}
