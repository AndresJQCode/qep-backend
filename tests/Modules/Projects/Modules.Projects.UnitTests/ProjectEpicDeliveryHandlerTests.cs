using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 802): registrar y revertir la entrega de una fase con sus cobros. «Hoy» es el 2026-12-22 en Bogotá. Lo que
/// depende del candado y de la transacción de verdad se prueba contra Postgres (<c>ProjectEpicDeliveryApiTests</c>).</summary>
public sealed class ProjectEpicDeliveryHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid SecondDeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b05");
    private static readonly Guid ServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly RecordEpicDeliveryRequest Accepted = new(Today, "Marta Ruiz", "Acta firmada");

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectChargeEventPublisher _events = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private static FakeExecutionContext Manager(Guid? tenant = null) => new(tenant ?? Tenant, ProjectsPermissions.Manage);

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _projects,
        _numbers,
        new FakeTimeEntryRepository(),
        _audit,
        _events,
        new FakeProjectBillingCutMarks(),
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        TestChargeComposer.Create(_charges, _members, plans: _plans),
        TestChargeComposer.PreInvoices(audit: _audit, context: context),
        TestChargeComposer.Gates(),
        TestChargeComposer.PurchaseOrders(_charges, context));

    private ProjectBoardComposer Composer(IExecutionContext context) =>
        TestBoardComposer.Create(context, _members, memberId: MemberId, charges: _charges, plans: _plans);

    private RecordEpicDeliveryHandler Recorder(IExecutionContext? context = null, DateTimeOffset? at = null)
    {
        context ??= Manager();
        return new(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            new FakeTenantClock(at ?? Now),
            _projects,
            Reader(),
            Writer(context),
            _audit,
            new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
            Composer(context),
            new RecordEpicDeliveryValidator());
    }

    private static ProjectsBillingMilestone Milestone(Guid id, string name, ProjectMilestoneTrigger trigger, Guid? phaseId = null) =>
        new(id, name, trigger, phaseId, null, null, new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null));

    private void SeedPlan(params ProjectsBillingMilestone[] milestones) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "COP",
            false,
            milestones.Length > 0
                ? milestones
                : [Milestone(DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase)],
            null, [], null, null, 0);

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, ServiceType, [new QuotedEstimate(Guid.CreateVersion7(), 2m)]);

    // La fase «Descubrimiento» de un proyecto cotizado con sus historias hechas.
    private Project DonePhase()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres"), Item("Mapa")])],
                [], string.Empty, string.Empty),
            null,
            Now);
        Finish(project);
        _projects.Add(project);
        return project;
    }

    private static void Finish(Project project)
    {
        foreach (var story in project.Stories.ToList())
        {
            project.MoveStory(story.Id, StoryColumn.Done, false, MemberId, Now);
        }
    }

    private static RecordEpicDeliveryCommand Command(Project project, RecordEpicDeliveryRequest? request = null, long? version = null) =>
        new(Tenant, project.Id, project.Epics[0].Id, version ?? project.Version, request ?? Accepted);

    private Task<ProjectBoardDto> RecordAsync(Project project) => Recorder().HandleAsync(Command(project), CancellationToken.None);

    private void AssertNothingHappened()
    {
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_charges.Stored);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_events.MilestonesDue);
    }

    // Un cobro de ese hito en el estado pedido, hecho antes de la entrega.
    private ProjectCharge Charged(Project project, Guid milestoneId, string state)
    {
        var amounts = new ProjectChargeAmounts(5000000m, 5000000m, 0m, 950000m);
        var earlier = Now.AddDays(-2);
        var number = _numbers.NextAsync(Tenant, CancellationToken.None).Result;
        if (state == "VoidedWithoutCharging")
        {
            var born = ProjectCharge.BornVoided(
                Tenant, project.Id, number, "Entrega", "COP", amounts, milestoneId, null, "No se cobra", earlier);
            _charges.Add(born);
            return born;
        }

        var charge = ProjectCharge.Mark(
            Tenant, project.Id, number, ProjectChargeKind.Milestone, "Entrega", "COP", amounts, milestoneId, null, earlier, null);
        if (state is "Invoiced" or "Paid")
        {
            charge.SetInvoice("FV-1", Today, MemberId, InvoiceGates.Of(), earlier);
        }

        if (state == "Paid")
        {
            charge.SetPayment(Today, null, Today, earlier);
        }

        if (state == "VoidedAfterMarked")
        {
            charge.Void("Se marcó por error", InvoiceGates.Of(), earlier.AddDays(1));
        }

        _charges.Add(charge);
        return charge;
    }

    [Fact]
    public async Task DeliveringAPhaseChargesItsMilestone()
    {
        SeedPlan(
            Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval),
            Milestone(DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase));
        var project = DonePhase();
        var version = project.Version;

        var board = await RecordAsync(project);

        var charge = Assert.Single(_charges.Stored);
        Assert.Equal(
            (ProjectChargeKind.Milestone, ProjectChargeStatus.Confirmed, (Guid?)DeliveryId, "Entrega de Descubrimiento", "COP"),
            (charge.Kind, charge.Status, charge.MilestoneId, charge.Concept, charge.Currency));
        Assert.Equal((5000000m, 950000m), (charge.Base, charge.TaxAmount));
        Assert.Equal(MemberId, charge.CreatedByMemberId);
        Assert.Equal(
            ["projects.charge.created", "projects.epic.delivery_recorded"],
            _audit.Entries.Select(entry => entry.Action).Order(StringComparer.Ordinal));
        var delivered = _audit.Entries.FindIndex(entry => entry.Action == "projects.epic.delivery_recorded");
        Assert.Equal(("epic", project.Epics[0].Id.ToString()), (_audit.Entries[delivered].ResourceType, _audit.Entries[delivered].ResourceId));
        Assert.Equal(["acceptedOn", "acceptedByName", "note"], _audit.ChangedFields[delivered]);
        Assert.Equal((DeliveryId, charge.Id, "Entrega de Descubrimiento", Today), Assert.Single(_events.MilestonesDue));
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
        Assert.Equal(version + 1, board.Version);
        var epic = Assert.Single(board.Epics);
        Assert.Equal((Today, "Marta Ruiz", "Acta firmada"), (epic.Delivery!.AcceptedOn, epic.Delivery.AcceptedByName, epic.Delivery.Note));
        Assert.Equal(MemberId, project.Epics[0].DeliveryRecordedByMemberId);
    }

    // CA-1.
    [Fact]
    public async Task RetryingDoesNotChargeTwice()
    {
        SeedPlan();
        var project = DonePhase();
        var version = project.Version;
        await RecordAsync(project);

        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => Recorder().HandleAsync(Command(project, version: version), CancellationToken.None));
        var again = await Assert.ThrowsAsync<ResourceConflictException>(() => RecordAsync(project));

        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.epic.already_delivered", again.Code);
        Assert.Single(_charges.Stored);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // Spec 2026-12-27 (tarjeta 832), CA-1: trabajo cotizado abierto fuera de la épica no deja cobrar el hito.
    [Fact]
    public async Task APhaseWithQuotedWorkOpenElsewhereIsNotCharged()
    {
        SeedPlan();
        var project = DonePhase();
        var map = project.Stories.Single(story => story.Title == "Mapa");
        project.MoveStory(map.Id, StoryColumn.InProgress, false, MemberId, Now);
        project.EditStory(map.Id, null, new StoryEdit(map.Title, null, null, null, null, []), MemberId, Now);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => RecordAsync(project));

        Assert.Equal("projects.epic.stories_open", error.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task EveryMilestoneOfThePhaseIsCharged()
    {
        SeedPlan(
            Milestone(DeliveryId, "Primera parte", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase),
            Milestone(SecondDeliveryId, "Segunda parte", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase));

        await RecordAsync(DonePhase());

        Assert.Equal(
            [(1L, (Guid?)DeliveryId), (2L, (Guid?)SecondDeliveryId)],
            _charges.Stored.Select(charge => (charge.Number, charge.MilestoneId)));
        Assert.Equal(2, _events.MilestonesDue.Count);
        Assert.Equal((1, 1), (_unitOfWork.Saves, _unitOfWork.Commits));
    }

    [Theory]
    [InlineData("Confirmed", 0)]
    [InlineData("Invoiced", 0)]
    [InlineData("Paid", 0)]
    [InlineData("VoidedAfterMarked", 1)]
    [InlineData("VoidedWithoutCharging", 0)]
    public async Task WhatWasDoneToTheMilestoneBeforeDecides(string state, int newCharges)
    {
        SeedPlan();
        var project = DonePhase();
        var earlier = Charged(project, DeliveryId, state);

        await RecordAsync(project);

        Assert.Equal(newCharges, _charges.Stored.Count(charge => charge.Id != earlier.Id));
        Assert.Equal(newCharges, _events.MilestonesDue.Count);
        Assert.True(project.Epics[0].IsDelivered);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // CA-3: ni un proyecto en blanco ni una épica creada en uno cotizado nacen de una fase, así que no hay hito que cobrar.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEpicWithoutAQuotedPhaseIsNotCharged(bool blank)
    {
        SeedPlan();
        var project = blank
            ? Project.CreateBlank(Tenant, "Interno", MemberId, ClientId, "Verde Esencial S.A.S.", Now)
            : DonePhase();
        if (blank)
        {
            _projects.Add(project);
        }

        var epic = project.AddEpic("Soporte", Now);
        project.AddStory("Extra", epic.Id, ServiceType, MemberId, Now);
        Finish(project);

        await Recorder().HandleAsync(
            new RecordEpicDeliveryCommand(Tenant, project.Id, epic.Id, project.Version, Accepted), CancellationToken.None);

        Assert.True(epic.IsDelivered);
        Assert.Empty(_charges.Stored);
        Assert.Equal(0, _unitOfWork.TransactionsBegun);
        Assert.Equal(1, _unitOfWork.Saves);
        // Sólo el tablero de la respuesta lee el plan (y en blanco no hay cotización que leer).
        Assert.Equal(blank ? 0 : 1, _plans.FindCalls);
    }

    [Fact]
    public async Task AProjectBilledByHoursIsNotCharged()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Executed, "COP", false,
            [Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval)], null, [], null, null, 0);
        var project = DonePhase();

        await RecordAsync(project);

        Assert.True(project.Epics[0].IsDelivered);
        Assert.Empty(_charges.Stored);
        Assert.Equal(0, _unitOfWork.TransactionsBegun);
    }

    [Fact]
    public async Task AnUnpaidAdvanceDoesNotHoldTheDelivery()
    {
        SeedPlan(
            Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval),
            Milestone(DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase));
        _plans.Plans[QuotationId] = _plans.Plans[QuotationId] with { AdvanceRequired = true };

        await RecordAsync(DonePhase());

        Assert.Equal(DeliveryId, Assert.Single(_charges.Stored).MilestoneId);
    }

    // 2026-12-23 02:00 UTC es todavía el 22 en Bogotá.
    [Fact]
    public async Task TheDayIsTheOneOfTheCompany()
    {
        SeedPlan();
        var project = DonePhase();
        var night = new DateTimeOffset(2026, 12, 23, 2, 0, 0, TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => Recorder(at: night).HandleAsync(
            Command(project, Accepted with { AcceptedOn = new DateOnly(2026, 12, 23) }), CancellationToken.None));

        Assert.Equal("validation.failed", error.Code);
        Assert.Equal("AcceptedOn", Assert.Single(error.FieldErrors).Key);
        AssertNothingHappened();

        await Recorder(at: night).HandleAsync(Command(project), CancellationToken.None);

        Assert.True(project.Epics[0].IsDelivered);
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        SeedPlan();
        var project = DonePhase();
        var command = Command(project);
        var empty = new RecordEpicDeliveryRequest(null, null, null);
        var unknown = command with { ProjectId = Guid.CreateVersion7(), EpicId = Guid.CreateVersion7() };

        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Recorder(new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work))
                .HandleAsync(unknown with { Request = empty }, CancellationToken.None));
        var foreigner = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Recorder(Manager(OtherTenant)).HandleAsync(command, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Recorder().HandleAsync(unknown with { Request = empty }, CancellationToken.None));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Recorder().HandleAsync(unknown, CancellationToken.None));
        var noEpic = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Recorder().HandleAsync(command with { EpicId = Guid.CreateVersion7(), ExpectedVersion = 99 }, CancellationToken.None));
        project.Pause(MemberId, Now);
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Recorder().HandleAsync(command with { ExpectedVersion = 99 }, CancellationToken.None));
        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            Recorder().HandleAsync(command with { ExpectedVersion = project.Version }, CancellationToken.None));

        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal("authorization.denied", foreigner.Code);
        Assert.Equal("projects.project.not_found", noProject.Code);
        Assert.Equal("projects.epic.not_found", noEpic.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.paused", paused.Code);
        AssertNothingHappened();
    }

    // El 409 va antes que las historias abiertas.
    [Fact]
    public async Task ADeliveredPhaseWithAReopenedStoryIsStillAlreadyDelivered()
    {
        SeedPlan();
        var project = DonePhase();
        project.DeliverEpic(project.Epics[0].Id, Today, "Marta Ruiz", null, MemberId, Today, Now);
        project.MoveStory(project.Stories[0].Id, StoryColumn.InProgress, false, MemberId, Now);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => RecordAsync(project));

        Assert.Equal("projects.epic.already_delivered", error.Code);
        AssertNothingHappened();
    }

    private RevertEpicDeliveryHandler Reverter(IExecutionContext? context = null)
    {
        context ??= Manager();
        return new(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            Reader(),
            Writer(context),
            _audit,
            Composer(context));
    }

    private static RevertEpicDeliveryCommand RevertCommand(Project project, long? version = null) =>
        new(Tenant, project.Id, project.Epics[0].Id, version ?? project.Version);

    private Task<ProjectBoardDto> RevertAsync(Project project) => Reverter().HandleAsync(RevertCommand(project), CancellationToken.None);

    private static void DeliverInTheAggregate(Project project) =>
        project.DeliverEpic(project.Epics[0].Id, Today, "Marta Ruiz", "Acta firmada", MemberId, Today, Now);

    [Fact]
    public async Task RevertingWithoutAChargeClearsTheDelivery()
    {
        SeedPlan(Milestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval));
        var project = DonePhase();
        DeliverInTheAggregate(project);
        var version = project.Version;

        var board = await RevertAsync(project);

        Assert.Null(Assert.Single(board.Epics).Delivery);
        Assert.Equal(version + 1, board.Version);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(
            ("projects.epic.delivery_reverted", "epic", project.Epics[0].Id.ToString()),
            (entry.Action, entry.ResourceType, entry.ResourceId));
        Assert.Equal(["acceptedOn", "acceptedByName", "note"], Assert.Single(_audit.ChangedFields));
        Assert.Equal((1, 0), (_unitOfWork.Saves, _unitOfWork.TransactionsBegun));
    }

    // CA-2: con un cobro vivo del hito no se toca nada, lo haya creado la entrega o no.
    [Theory]
    [InlineData("CreatedByTheDelivery")]
    [InlineData("Confirmed")]
    [InlineData("Invoiced")]
    [InlineData("Paid")]
    public async Task ALiveChargeBlocksTheRevert(string state)
    {
        SeedPlan();
        var project = DonePhase();
        if (state == "CreatedByTheDelivery")
        {
            await RecordAsync(project);
        }
        else
        {
            Charged(project, DeliveryId, state);
            DeliverInTheAggregate(project);
        }

        var charge = Assert.Single(_charges.Stored);
        var before = (charge.Status, charge.Version);
        var saves = _unitOfWork.Saves;
        var commits = _unitOfWork.Commits;
        var audited = _audit.Entries.Count;

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => RevertAsync(project));

        Assert.Equal("projects.epic.delivery_charged", error.Code);
        Assert.Equal(before, (charge.Status, charge.Version));
        Assert.True(project.Epics[0].IsDelivered);
        Assert.Equal((saves, commits, audited), (_unitOfWork.Saves, _unitOfWork.Commits, _audit.Entries.Count));
    }

    [Fact]
    public async Task AfterVoidingTheChargeItRevertsAndTheNextDeliveryChargesAgain()
    {
        SeedPlan();
        var project = DonePhase();
        await RecordAsync(project);
        _charges.Stored[0].Void("La entrega se registró por error", InvoiceGates.Of(), Now.AddHours(1));

        await RevertAsync(project);
        await RecordAsync(project);

        Assert.Equal(
            [ProjectChargeStatus.Voided, ProjectChargeStatus.Confirmed], _charges.Stored.Select(charge => charge.Status));
        Assert.True(project.Epics[0].IsDelivered);
    }

    [Fact]
    public async Task OneLiveMilestoneOfTwoBlocksTheRevert()
    {
        SeedPlan(
            Milestone(DeliveryId, "Primera parte", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase),
            Milestone(SecondDeliveryId, "Segunda parte", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase));
        var project = DonePhase();
        await RecordAsync(project);
        _charges.Stored[0].Void("No va", InvoiceGates.Of(), Now.AddHours(1));

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => RevertAsync(project));

        Assert.Equal("projects.epic.delivery_charged", error.Code);
        Assert.True(project.Epics[0].IsDelivered);
    }

    [Fact]
    public async Task RevertingWhatIsNotDeliveredChangesNothing()
    {
        SeedPlan();
        var project = DonePhase();
        var version = project.Version;

        var board = await RevertAsync(project);

        Assert.Equal(version, board.Version);
        AssertNothingHappened();
    }

    [Fact]
    public async Task TheRevertErrorsComeInOrder()
    {
        SeedPlan();
        var project = DonePhase();
        DeliverInTheAggregate(project);
        var command = RevertCommand(project);

        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Reverter(new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work))
                .HandleAsync(command with { ProjectId = Guid.CreateVersion7() }, CancellationToken.None));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Reverter().HandleAsync(command with { ProjectId = Guid.CreateVersion7() }, CancellationToken.None));
        var noEpic = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Reverter().HandleAsync(command with { EpicId = Guid.CreateVersion7(), ExpectedVersion = 99 }, CancellationToken.None));
        project.Pause(MemberId, Now);
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Reverter().HandleAsync(command with { ExpectedVersion = 99 }, CancellationToken.None));
        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            Reverter().HandleAsync(command with { ExpectedVersion = project.Version }, CancellationToken.None));

        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal("projects.project.not_found", noProject.Code);
        Assert.Equal("projects.epic.not_found", noEpic.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.paused", paused.Code);
        Assert.True(project.Epics[0].IsDelivered);
        AssertNothingHappened();
    }
}
