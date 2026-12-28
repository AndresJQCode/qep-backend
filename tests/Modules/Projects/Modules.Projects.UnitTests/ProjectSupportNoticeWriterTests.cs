using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Cuándo publica el aviso del plazo de soporte que vence (tarjeta 806) desde el barrido, con los puertos como dobles.</summary>
public sealed class ProjectSupportNoticeWriterTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid ClosingId = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly DateOnly EndsOn = new(2027, 1, 2);
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectsUnitOfWork _unitOfWork = new() { StatusUnderLock = ProjectStatus.Closed };
    private readonly FakeProjectSupportFeed _feed = new();
    private readonly FakeProjectSupportNoticeMarks _marks = new();
    private readonly FakeProjectSupportEventPublisher _events = new();

    public ProjectSupportNoticeWriterTests() => _feed.ClosingIds[ProjectId] = ClosingId;

    private Task<bool> NotifyAsync() =>
        new ProjectSupportNoticeWriter(_unitOfWork, _feed, _marks, _events).NotifyEndingAsync(
            Tenant, new ProjectSupportEnding(ProjectId, "Portal de pacientes", Responsible, ClosingId, EndsOn), Now, CancellationToken.None);

    private void AssertNothingHappened()
    {
        Assert.Empty(_marks.Marked);
        Assert.Empty(_events.Events);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task TheResponsibleIsToldOnce()
    {
        Assert.True(await NotifyAsync());
        Assert.False(await NotifyAsync());

        Assert.Equal(
            new FakeProjectSupportEventPublisher.Ending(Tenant, ProjectId, "Portal de pacientes", Responsible, ClosingId, EndsOn),
            Assert.Single(_events.Events));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task AProjectReopenedMeanwhileIsNotNotified()
    {
        _feed.ClosingIds.Clear();

        Assert.False(await NotifyAsync());

        AssertNothingHappened();
    }

    [Fact]
    public async Task AProjectClosedAgainMeanwhileIsNotNotifiedWithTheOldDate()
    {
        _feed.ClosingIds[ProjectId] = Guid.CreateVersion7();

        Assert.False(await NotifyAsync());

        AssertNothingHappened();
    }

    [Fact]
    public async Task AProjectThatNoLongerExistsIsNotNotified()
    {
        _unitOfWork.StatusUnderLock = null;

        Assert.False(await NotifyAsync());

        AssertNothingHappened();
    }
}
