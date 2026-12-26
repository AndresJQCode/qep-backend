using System.Globalization;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Cuándo publica el escritor de las horas y qué lleva el evento (tarjeta 790), con los puertos como dobles.</summary>
public sealed class ProjectHoursWriterTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 25);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectHoursNoticeRepository _notices = new();
    private readonly FakeProjectHoursEventPublisher _events = new();
    private readonly CapturingLogger<ProjectHoursWriter> _logger = new();

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, null, [new QuotedEstimate(Developer, 8m)]);

    /// <summary>1920 minutos estimados; con la fase opcional, 2400.</summary>
    private Project QuotedProject()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true, [Item("Talleres"), Item("Mapa de procesos")]),
                    new QuotedPhase(Guid.CreateVersion7(), "App móvil", true, true, [Item("App iOS y Android")]),
                    new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item("Conector")]),
                ],
                [Item("Capacitación")],
                string.Empty,
                string.Empty),
            Responsible,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private TimeEntry Log(Project project, int minutes)
    {
        var entry = project.LogTime(project.Stories[0].Id, Responsible, new TimeEntryValues(Today, minutes, null), Today, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    private Task SaveAsync(Project project) =>
        TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _events, _logger)
            .SaveAsync(Tenant, project.Id, Now, CancellationToken.None);

    [Fact]
    public async Task ReachingAThresholdPublishesItOnce()
    {
        var project = QuotedProject();
        Log(project, 1440);

        await SaveAsync(project);
        Log(project, 60);
        await SaveAsync(project);

        Assert.Equal(
            new FakeProjectHoursEventPublisher.Published(
                Tenant, project.Id, "Portal de pacientes", Responsible, HoursStatus.AtRisk, 1440, 1920, 1),
            Assert.Single(_events.Events));
        Assert.Equal(2, _unitOfWork.Commits);
    }

    [Fact]
    public async Task JumpingBothThresholdsPublishesOnlyOver()
    {
        var project = QuotedProject();
        Log(project, 1440);
        Log(project, 481);

        await SaveAsync(project);

        var published = Assert.Single(_events.Events);
        Assert.Equal((HoursStatus.Over, 1921, 1), (published.Status, published.LoggedMinutes, published.Notice));
    }

    [Fact]
    public async Task GoingDownIsSilentAndCrossingAgainNotifies()
    {
        var project = QuotedProject();
        Log(project, 1439);
        var last = Log(project, 1);
        await SaveAsync(project);

        _entries.Stored.Remove(last);
        await SaveAsync(project);
        Log(project, 1);
        await SaveAsync(project);

        Assert.Equal([(1440, 1), (1440, 2)], _events.Events.Select(published => (published.LoggedMinutes, published.Notice)));
    }

    [Fact]
    public async Task WithoutAnEstimateNothingIsPublished()
    {
        var project = Project.CreateBlank(
            Tenant, "En blanco", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        project.AddStory("Historia", null, Guid.CreateVersion7(), Responsible, Now);
        Log(project, 1440);

        await SaveAsync(project);

        Assert.Empty(_events.Events);
        Assert.Empty(_notices.Stored);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    // Tarjeta 812: pasar el estimado nunca rechaza el cambio, y un estimado que no se puede calcular tampoco. 40 000 000 h no caben en minutos
    // de un int, y decimal.MaxValue desborda al pasarlas a minutos.
    [Theory]
    [InlineData("40000000")]
    [InlineData("79228162514264337593543950335")]
    public async Task AnEstimateThatOverflowsSavesTheChangeWithoutANotice(string hours)
    {
        var item = new QuotedItem(
            Guid.CreateVersion7(), "Uno", null, null,
            [new QuotedEstimate(Developer, decimal.Parse(hours, CultureInfo.InvariantCulture))]);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Proyecto roto",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0002", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [item], string.Empty, string.Empty),
            Responsible,
            Now);
        _projects.Add(project);
        Log(project, 1440);

        await SaveAsync(project);

        Assert.Equal(1, _unitOfWork.Commits);
        Assert.Empty(_events.Events);
        Assert.Empty(_notices.Stored);
        var error = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains(project.Id.ToString(), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Proyecto roto", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProjectStatus.Closed, "projects.project.finished")]
    [InlineData(ProjectStatus.Cancelled, "projects.project.finished")]
    [InlineData(ProjectStatus.Paused, "projects.project.paused")]
    [InlineData(null, "projects.project.not_found")]
    public async Task TimeIsNotSavedOnAProjectThatFinishedMeanwhile(ProjectStatus? underLock, string code)
    {
        var project = QuotedProject();
        _unitOfWork.StatusUnderLock = underLock;

        var error = await Assert.ThrowsAnyAsync<Exception>(() => SaveTimeAsync(project));

        Assert.Equal(
            code,
            error switch
            {
                ResourceConflictException conflict => conflict.Code,
                ProjectsDomainException domain => domain.Code,
                ResourceNotFoundException missing => missing.Code,
                _ => error.GetType().Name,
            });
        Assert.Equal(
            underLock switch
            {
                ProjectStatus.Paused => typeof(ProjectsDomainException),
                null => typeof(ResourceNotFoundException),
                _ => typeof(ResourceConflictException),
            },
            error.GetType());
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task TimeOfAnActiveProjectIsSavedOnce()
    {
        var project = QuotedProject();

        await SaveTimeAsync(project);

        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    private Task SaveTimeAsync(Project project) =>
        TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _events, _logger)
            .SaveTimeAsync(Tenant, project.Id, project.Id, Now, CancellationToken.None);

    [Fact]
    public async Task TheMinutesAreSummedUnderTheLock()
    {
        var project = QuotedProject();
        Log(project, 700);
        // Los 740 de otra petición sólo se ven después de su commit, que es cuando ésta recibe el candado: leer antes pierde el aviso.
        _unitOfWork.OnHoursLock = _ => Log(project, 740);

        await SaveAsync(project);

        var published = Assert.Single(_events.Events);
        Assert.Equal((HoursStatus.AtRisk, 1440, 1), (published.Status, published.LoggedMinutes, published.Notice));
    }

    [Fact]
    public async Task TheNotifiedLevelIsReadUnderTheLock()
    {
        var project = QuotedProject();
        Log(project, 1440);
        // La otra petición ya avisó ese umbral y confirmó mientras ésta esperaba: leer antes lo avisaría dos veces.
        _unitOfWork.OnHoursLock = _ =>
        {
            var notice = ProjectHoursNotice.Start(Tenant, project.Id, Now);
            notice.Observe(HoursStatus.AtRisk, Now);
            _notices.Stored.Add(notice);
        };

        await SaveAsync(project);

        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task TheEstimateIsTheOneSavedUnderTheLock()
    {
        var project = QuotedProject();
        Log(project, 1440);
        // Otra petición agregó la fase mientras ésta esperaba el candado.
        _unitOfWork.OnHoursLock = _ => project.AddOptionalPhase(IntegrationsPhase, null, Now);

        await SaveAsync(project);

        Assert.Empty(_events.Events);
        Assert.Equal([project.Id], _unitOfWork.LockedHours);
    }
}
