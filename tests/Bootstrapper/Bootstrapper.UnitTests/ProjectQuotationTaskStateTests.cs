using Modules.Quotations.Application;
using Modules.Support.Application;
using Modules.Support.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2 (D-8): el adaptador de las tareas de la cotización traduce el estado de Soporte a los tres que la pantalla
/// dibuja. El esperado de cada estado está escrito a mano; un valor nuevo de <see cref="SupportTicketStatus"/> deja roja la prueba
/// hasta que alguien decida a cuál de los tres va.
/// </summary>
public sealed class ProjectQuotationTaskStateTests
{
    private static readonly DateTimeOffset Resolved = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Closed = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    public static TheoryData<SupportTicketStatus, ProjectTaskState> Expected => new()
    {
        { SupportTicketStatus.New, ProjectTaskState.Pending },
        { SupportTicketStatus.Open, ProjectTaskState.InProgress },
        { SupportTicketStatus.WaitingOnCustomer, ProjectTaskState.InProgress },
        { SupportTicketStatus.WaitingInternal, ProjectTaskState.InProgress },
        { SupportTicketStatus.Resolved, ProjectTaskState.Done },
        { SupportTicketStatus.Closed, ProjectTaskState.Done },
    };

    [Fact]
    public void EverySupportStatusIsCoveredByTheTable() =>
        Assert.Equal(
            [.. Enum.GetValues<SupportTicketStatus>().Order()],
            [.. Expected.Select(row => row.Data.Item1).Order()]);

    [Theory]
    [MemberData(nameof(Expected))]
    public void EverySupportStatusHasItsTaskState(SupportTicketStatus status, ProjectTaskState expected) =>
        Assert.Equal(expected, ProjectQuotationTasks.ToView(Task(status, null, null)).State);

    [Theory]
    [InlineData(SupportTicketStatus.New)]
    [InlineData(SupportTicketStatus.Open)]
    [InlineData(SupportTicketStatus.WaitingInternal)]
    public void ATaskThatIsNotDoneHasNoDoneAt(SupportTicketStatus status) =>
        Assert.Null(ProjectQuotationTasks.ToView(Task(status, Resolved, Closed)).DoneAt);

    [Fact]
    public void DoneAtIsClosedOrResolvedOnlyWhenDone()
    {
        Assert.Equal(Resolved, ProjectQuotationTasks.ToView(Task(SupportTicketStatus.Resolved, Resolved, null)).DoneAt);
        Assert.Equal(Closed, ProjectQuotationTasks.ToView(Task(SupportTicketStatus.Closed, Resolved, Closed)).DoneAt);
        Assert.Equal(Resolved, ProjectQuotationTasks.ToView(Task(SupportTicketStatus.Closed, Resolved, null)).DoneAt);
    }

    private static SupportOriginTaskView Task(SupportTicketStatus status, DateTimeOffset? resolvedAt, DateTimeOffset? closedAt) =>
        new(
            Guid.Parse("01900000-0000-7000-8000-000000000a01"),
            "TAR-0001",
            "Estimar alcance y horas",
            Guid.Parse("01900000-0000-7000-8000-000000000b01"),
            "Tomás Rueda",
            new DateOnly(2027, 1, 20),
            status,
            resolvedAt,
            closedAt,
            Resolved);
}
