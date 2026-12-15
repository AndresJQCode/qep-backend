using Modules.Support.Domain;

namespace Modules.Support.UnitTests;

// Spec 2026-12-15 D-13: lo que cada evento de la cotización le hace a su tarea. Los esperados están escritos a mano, no salen del
// mismo switch del código.
public sealed class SupportOriginTaskTransitionsTests
{
    public static TheoryData<SupportOriginEvent, SupportTicketStatus, SupportTicketStatus?> EventsByState => new()
    {
        { SupportOriginEvent.EstimationStarted, SupportTicketStatus.New, SupportTicketStatus.Open },
        { SupportOriginEvent.EstimationStarted, SupportTicketStatus.Open, null },
        { SupportOriginEvent.EstimationStarted, SupportTicketStatus.WaitingInternal, null },
        { SupportOriginEvent.EstimationStarted, SupportTicketStatus.Resolved, null },
        { SupportOriginEvent.EstimationStarted, SupportTicketStatus.Closed, null },
        { SupportOriginEvent.ScopeSubmitted, SupportTicketStatus.New, SupportTicketStatus.Resolved },
        { SupportOriginEvent.ScopeSubmitted, SupportTicketStatus.Open, SupportTicketStatus.Resolved },
        { SupportOriginEvent.ScopeSubmitted, SupportTicketStatus.WaitingInternal, SupportTicketStatus.Resolved },
        { SupportOriginEvent.ScopeSubmitted, SupportTicketStatus.Resolved, null },
        { SupportOriginEvent.ScopeSubmitted, SupportTicketStatus.Closed, null },
        { SupportOriginEvent.ReturnedToEstimation, SupportTicketStatus.New, null },
        { SupportOriginEvent.ReturnedToEstimation, SupportTicketStatus.Open, null },
        { SupportOriginEvent.ReturnedToEstimation, SupportTicketStatus.WaitingInternal, null },
        { SupportOriginEvent.ReturnedToEstimation, SupportTicketStatus.Resolved, SupportTicketStatus.Open },
        { SupportOriginEvent.ReturnedToEstimation, SupportTicketStatus.Closed, null },
    };

    [Theory]
    [MemberData(nameof(EventsByState))]
    public void EachEventMovesOnlyWhatItShould(SupportOriginEvent @event, SupportTicketStatus current, SupportTicketStatus? expected) =>
        Assert.Equal(expected, SupportOriginTaskTransitions.TargetFor(@event, current));

    // CA-2: una cerrada sigue cerrada.
    [Theory]
    [InlineData(SupportOriginEvent.EstimationStarted)]
    [InlineData(SupportOriginEvent.ScopeSubmitted)]
    [InlineData(SupportOriginEvent.ReturnedToEstimation)]
    public void AClosedTaskStaysClosed(SupportOriginEvent @event) =>
        Assert.Null(SupportOriginTaskTransitions.TargetFor(@event, SupportTicketStatus.Closed));

    [Fact]
    public void EveryTargetIsAnAllowedTransition()
    {
        foreach (var @event in Enum.GetValues<SupportOriginEvent>())
        {
            foreach (var current in Enum.GetValues<SupportTicketStatus>())
            {
                if (SupportOriginTaskTransitions.TargetFor(@event, current) is { } target)
                {
                    Assert.Contains(target, SupportTicketStatuses.AllowedFor(current, isInternal: true));
                }
            }
        }
    }
}
