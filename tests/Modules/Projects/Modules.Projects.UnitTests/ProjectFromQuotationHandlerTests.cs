using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19, pasos 5 y 6: el orden de los errores de la cotización y el líder sugerido en la vista previa. Los puertos
/// hacia otros módulos son dobles (borde); el repositorio de proyectos es el de memoria.</summary>
public sealed class ProjectFromQuotationHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid LeadId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid ExtraPhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid SkippedPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly string[] Manager = [ProjectsPermissions.Read, ProjectsPermissions.Manage];

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsQuotationSource _quotations = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private static ProjectsQuotationItem Item(string text) => new(Guid.CreateVersion7(), text, null, null, []);

    private static ProjectsQuotationFacts Facts(
        bool hasPlan = true,
        bool approved = true,
        string? customerName = "Verde Esencial S.A.S.",
        string? planName = "Portal de pacientes",
        ProjectsQuotationItem[]? loose = null) => new(
        QuotationId,
        "COT-0001",
        ClientId,
        customerName,
        LeadId,
        hasPlan,
        approved,
        hasPlan ? planName : null,
        hasPlan
            ? new ProjectsQuotationScope(
                [
                    new ProjectsQuotationPhase(DiscoveryPhase, "Descubrimiento", false, [Item("Talleres"), Item("Entrevistas")]),
                    new ProjectsQuotationPhase(ExtraPhase, "App móvil", true, [Item("App")]),
                    new ProjectsQuotationPhase(SkippedPhase, "Integraciones", true, [Item("Conector")]),
                ],
                loose ?? [Item("Capacitación")],
                string.Empty,
                string.Empty)
            : null,
        [ExtraPhase]);

    private ProjectQuotationGate Gate() => new(_quotations, _projects);

    private GetProjectQuotationPreviewHandler PreviewHandler() =>
        new(new FakeExecutionContext(Tenant, Manager), new FakeTenantModules(), Gate(), _members);

    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    private static Project ProjectOfTheQuotation() => Project.CreateFromQuotation(
        Tenant,
        "Portal",
        LeadId,
        new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
        new QuotedScope([], [], string.Empty, string.Empty),
        null,
        DateTimeOffset.UtcNow);

    private CreateProjectFromQuotationHandler CreateHandler() => new(
        new FakeExecutionContext(Tenant, Manager),
        new FakeTenantModules(),
        new FakeClock(DateTimeOffset.UtcNow),
        Gate(),
        _members,
        _projects,
        _unitOfWork,
        new FakeProjectsAuditPublisher(),
        new CreateProjectFromQuotationValidator(),
        new ProjectsCaller(new FakeMembershipDirectory(LeadId), new FakeExecutionContext(Tenant, Manager)),
        TestBoardComposer.Create(new FakeExecutionContext(Tenant, Manager), _members));

    [Fact]
    public async Task ThePreviewProposesTheLeadOnlyWhenEligible()
    {
        _quotations.Facts[QuotationId] = Facts();

        var notEligible = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var eligible = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);

        Assert.Null(notEligible.LeadMemberId);
        Assert.Equal(LeadId, eligible.LeadMemberId);
        Assert.Equal(["Descubrimiento", "App móvil"], eligible.Epics.Select(epic => epic.Name));
        Assert.Equal(["Talleres", "Entrevistas"], eligible.Epics[0].Stories.Select(story => story.Title));
        Assert.Equal(["Integraciones"], eligible.ExcludedOptionalPhases.Select(phase => phase.Name));
    }

    [Fact]
    public async Task AMissingCustomerNameShowsSinNombreInThePreviewAndTheProject()
    {
        _quotations.Facts[QuotationId] = Facts(customerName: null);
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));

        var preview = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);
        var board = await CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Portal", LeadId)),
            CancellationToken.None);

        Assert.Equal("Sin nombre", preview.CustomerName);
        Assert.Equal("Sin nombre", board.CustomerName);
    }

    [Fact]
    public async Task ThePreviewNameFallsBackToTheQuotationNumberWithoutAPlanName()
    {
        _quotations.Facts[QuotationId] = Facts(planName: null);

        var preview = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);

        Assert.Equal("COT-0001", preview.Name);
    }

    [Fact]
    public async Task ThePreviewListsTheLooseItemsInTheirOrder()
    {
        var (training, manual) = (Item("Capacitación"), Item("Manual"));
        _quotations.Facts[QuotationId] = Facts(loose: [training, manual]);

        var preview = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);

        Assert.Equal(
            [(training.Id, "Capacitación"), (manual.Id, "Manual")],
            preview.LooseStories.Select(story => (story.ItemId, story.Title)));
        Assert.DoesNotContain(
            preview.Epics.SelectMany(epic => epic.Stories), story => story.ItemId == training.Id || story.ItemId == manual.Id);
    }

    [Fact]
    public async Task ThePreviewWithoutLooseItemsHasAnEmptyList()
    {
        _quotations.Facts[QuotationId] = Facts(loose: []);

        var preview = await PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None);

        Assert.NotNull(preview.LooseStories);
        Assert.Empty(preview.LooseStories);
    }

    [Fact]
    public async Task TheGateChecksExistenceThenApprovalThenAnExistingProject()
    {
        var handler = PreviewHandler();
        var query = new GetProjectQuotationPreviewQuery(Tenant, QuotationId);

        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => handler.HandleAsync(query, CancellationToken.None));
        Assert.Equal("projects.quotation.not_found", missing.Code);

        _quotations.Facts[QuotationId] = Facts(hasPlan: false);
        var planless = await Assert.ThrowsAsync<ProjectsDomainException>(() => handler.HandleAsync(query, CancellationToken.None));
        Assert.Equal("projects.project.quotation_not_approved", planless.Code);

        _quotations.Facts[QuotationId] = Facts(approved: false);
        var notApproved = await Assert.ThrowsAsync<ProjectsDomainException>(() => handler.HandleAsync(query, CancellationToken.None));
        Assert.Equal("projects.project.quotation_not_approved", notApproved.Code);

        _quotations.Facts[QuotationId] = Facts();
        _projects.Add(Project.CreateFromQuotation(
            Tenant,
            "Portal",
            LeadId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            LeadId,
            DateTimeOffset.UtcNow));
        var taken = await Assert.ThrowsAnyAsync<ResourceConflictException>(() => handler.HandleAsync(query, CancellationToken.None));
        Assert.Equal("projects.project.quotation_has_project", taken.Code);
    }

    [Fact]
    public async Task ThePreviewOfAQuotationWithProjectIs409WithItsProjectId()
    {
        _quotations.Facts[QuotationId] = Facts();
        var existing = ProjectOfTheQuotation();
        _projects.Add(existing);

        var taken = await Assert.ThrowsAsync<ProjectQuotationHasProjectException>(
            () => PreviewHandler().HandleAsync(new GetProjectQuotationPreviewQuery(Tenant, QuotationId), CancellationToken.None));

        Assert.Equal("projects.project.quotation_has_project", taken.Code);
        Assert.Equal(existing.Id, taken.ProjectId);
        Assert.Equal(existing.Id, taken.ProblemExtensions["projectId"]);
    }

    [Fact]
    public async Task CreatingForAQuotationWithProjectIs409WithItsProjectId()
    {
        _quotations.Facts[QuotationId] = Facts();
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var existing = ProjectOfTheQuotation();
        _projects.Add(existing);

        var taken = await Assert.ThrowsAsync<ProjectQuotationHasProjectException>(() => CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Otro", LeadId)),
            CancellationToken.None));

        Assert.Equal("projects.project.quotation_has_project", taken.Code);
        Assert.Equal(existing.Id, taken.ProjectId);
        Assert.Equal(existing.Id, taken.ProblemExtensions["projectId"]);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task WhenTheUniqueIndexSeparatesTwoCreationsTheLoserGetsTheWinnersId()
    {
        _quotations.Facts[QuotationId] = Facts();
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var winner = ProjectOfTheQuotation();
        var indexConflict = new ResourceConflictException("projects.project.quotation_has_project", "That quotation already has a project.");
        // La otra creación gana la carrera entre la compuerta y el guardado: el índice único responde por ella. El repositorio de memoria
        // ya tiene el proyecto de ésta (Add); la base, que es lo que se relee, no: sólo tiene al ganador.
        _unitOfWork.OnSave = () =>
        {
            _projects.Stored.Clear();
            _projects.Add(winner);
            throw indexConflict;
        };

        var lost = await Assert.ThrowsAsync<ProjectQuotationHasProjectException>(() => CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Otro", LeadId)),
            CancellationToken.None));

        Assert.Equal("projects.project.quotation_has_project", lost.Code);
        Assert.Equal(winner.Id, lost.ProjectId);
        Assert.Same(indexConflict, lost.InnerException);
    }

    // Tarjeta 682, D-3: la unidad de trabajo traduce un interbloqueo a 412; si la otra creación ya dejó su proyecto, la perdedora recibe el 409.
    [Fact]
    public async Task WhenAWriteRaceLeavesAWinnerTheLoserGetsItsId()
    {
        _quotations.Facts[QuotationId] = Facts();
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var winner = ProjectOfTheQuotation();
        var race = new RequestConcurrencyException("concurrency.conflict", "The project changed while the operation was being committed.");
        _unitOfWork.OnSave = () =>
        {
            _projects.Stored.Clear();
            _projects.Add(winner);
            throw race;
        };

        var lost = await Assert.ThrowsAsync<ProjectQuotationHasProjectException>(() => CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Otro", LeadId)),
            CancellationToken.None));

        Assert.Equal("projects.project.quotation_has_project", lost.Code);
        Assert.Equal(winner.Id, lost.ProjectId);
        Assert.Same(race, lost.InnerException);
    }

    [Fact]
    public async Task AWriteRaceWithoutAWinnerStaysAConcurrencyConflict()
    {
        _quotations.Facts[QuotationId] = Facts();
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var race = new RequestConcurrencyException("concurrency.conflict", "The project changed while the operation was being committed.");
        // Ningún proyecto de la cotización quedó guardado: no hay a quién nombrar, y quien llama puede reintentar.
        _unitOfWork.OnSave = () =>
        {
            _projects.Stored.Clear();
            throw race;
        };

        var lost = await Assert.ThrowsAsync<RequestConcurrencyException>(() => CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Otro", LeadId)),
            CancellationToken.None));

        Assert.Same(race, lost);
    }

    [Fact]
    public async Task AConflictWithoutAWinnerKeepsThePlain409()
    {
        _quotations.Facts[QuotationId] = Facts();
        _members.Eligible.Add(new ProjectsMember(LeadId, "Lina Líder", "lina@example.com"));
        var indexConflict = new ResourceConflictException("projects.project.quotation_has_project", "That quotation already has a project.");
        // La base no tiene ningún proyecto de la cotización (el de esta creación no se guardó): la relectura no encuentra ganador.
        _unitOfWork.OnSave = () =>
        {
            _projects.Stored.Clear();
            throw indexConflict;
        };

        var lost = await Assert.ThrowsAsync<ResourceConflictException>(() => CreateHandler().HandleAsync(
            new CreateProjectFromQuotationCommand(Tenant, new CreateProjectFromQuotationRequest(QuotationId, "Otro", LeadId)),
            CancellationToken.None));

        Assert.Same(indexConflict, lost);
    }
}
