using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08, eliminación de empresa: el registro que sobrevive a la empresa.</summary>
public sealed class TenantDeletionTests
{
    private static readonly DateTimeOffset RequestedAt = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = RequestedAt.AddMinutes(10);
    private static readonly TenantId Target = TenantId.New();
    private static readonly Guid Operator = Guid.CreateVersion7();

    private static TenantDeletion NewDeletion(string? note = "Empresa de pruebas") =>
        TenantDeletion.Request(Target, "origen-botanico", "Origen Botánico", note, Operator, RequestedAt);

    private static TenantDeletion FailedDeletion()
    {
        var deletion = NewDeletion();
        deletion.Fail("TimeoutException: R2 did not answer");
        return deletion;
    }

    [Fact]
    public void RequestStartsRunningAndKeepsTheSnapshotOfWhoAndWhat()
    {
        var deletion = NewDeletion();

        Assert.Equal((TenantDeletionStatus.Running, 0), (deletion.Status, deletion.Attempts));
        Assert.Equal(
            (Target, "origen-botanico", "Origen Botánico", "Empresa de pruebas", Operator, RequestedAt),
            (deletion.TenantId, deletion.Slug, deletion.DisplayName, deletion.Note, deletion.RequestedBy, deletion.RequestedAt));
        Assert.Null(deletion.LeaseUntil);
        Assert.Null(deletion.CompletedAt);
    }

    [Fact]
    public void ABlankNoteIsNoNote() => Assert.Null(NewDeletion("   ").Note);

    [Fact]
    public void ANoteOverThreeHundredCharactersIsRejectedAndThreeHundredPasses()
    {
        Assert.Throws<TenantDomainException>(() => NewDeletion(new string('x', 301)));
        Assert.Equal(300, NewDeletion(new string('x', 300)).Note!.Length);
    }

    [Fact]
    public void FailLeavesItFailedWithTheCauseCutToTheColumn()
    {
        var deletion = NewDeletion();

        deletion.Fail(new string('e', 600));

        Assert.Equal(TenantDeletionStatus.Failed, deletion.Status);
        Assert.Equal(512, deletion.LastError!.Length);
    }

    [Fact]
    public void RetryFromFailedRunsAgainFromTheFirstAttempt()
    {
        var deletion = FailedDeletion();

        deletion.Retry();

        Assert.Equal((TenantDeletionStatus.Running, 0), (deletion.Status, deletion.Attempts));
        Assert.Null(deletion.LeaseUntil);
    }

    [Fact]
    public void RetryFromRunningIsRejected() =>
        Assert.Throws<TenantDomainException>(() => NewDeletion().Retry());

    [Fact]
    public void RetryFromCompletedIsRejected()
    {
        var deletion = NewDeletion();
        deletion.Complete(Later, new Dictionary<string, int>());

        Assert.Throws<TenantDomainException>(deletion.Retry);
    }

    [Fact]
    public void CompleteKeepsWhenItEndedAndWhatWasPurged()
    {
        var deletion = NewDeletion();

        deletion.Complete(Later, new Dictionary<string, int> { ["storage"] = 3 });

        Assert.Equal((TenantDeletionStatus.Completed, (DateTimeOffset?)Later), (deletion.Status, deletion.CompletedAt));
        Assert.Equal(3, deletion.PurgedRows!["storage"]);
    }

    // Tarjeta 720: las filas de la empresa en el outbox se purgan 15 minutos después de cerrar, no antes.
    [Fact]
    public void CompletingSchedulesTheOutboxPurge()
    {
        var deletion = NewDeletion();
        Assert.Null(deletion.OutboxPurgeDueAt);

        deletion.Complete(Later, new Dictionary<string, int>());

        Assert.Equal(Later.AddMinutes(15), deletion.OutboxPurgeDueAt);
    }

    // Spec 2026-12-10 §2.4: la baja ante los proveedores se anota una sola vez, mientras la eliminación corre.
    [Fact]
    public void ANewDeletionHasNotOffboardedYet() => Assert.Null(NewDeletion().ProviderOffboarding);

    [Fact]
    public void TheProviderOffboardingIsRecordedOnce()
    {
        var deletion = NewDeletion();
        TenantDeletionProviderEntry[] entries =
        [
            new("whatsapp-cloud", "222", "Failed", "http_500"),
            new("shopify", "tienda-a.myshopify.com", "Done", null),
        ];

        deletion.RecordProviderOffboarding(entries);

        Assert.Equal(entries, deletion.ProviderOffboarding);
        Assert.Throws<InvalidOperationException>(() => deletion.RecordProviderOffboarding([]));

        var completed = NewDeletion();
        completed.Complete(Later, new Dictionary<string, int>());
        Assert.Throws<InvalidOperationException>(() => completed.RecordProviderOffboarding(entries));
        Assert.Throws<InvalidOperationException>(() => FailedDeletion().RecordProviderOffboarding(entries));
    }

    // RequestDeletion está en TenantStatusTests.
    // La empresa se va entera: la regla del dueño no aplica, y el evento es el mismo de quitar a un miembro para que
    // OrphanUserCleanupWorker y SessionRevocationWorker hagan lo suyo.
    [Fact]
    public void ReleasingTheOwnerMembershipWithTheTenantRaisesTheRemovedEvent()
    {
        var userId = Guid.CreateVersion7();
        var membership = Membership.CreateActive(
            MembershipId.New(), userId, Target, [Membership.AdminRole], Membership.RegistrationOrigin, RequestedAt);
        membership.PullDomainEvents();

        membership.ReleaseWithTenant(Later);

        Assert.Equal(MembershipState.Removed, membership.State);
        var removed = Assert.IsType<MembershipRemovedDomainEvent>(Assert.Single(membership.DomainEvents));
        Assert.Equal((membership.Id, Target, userId, Later), (removed.MembershipId, removed.TenantId, removed.UserId, removed.OccurredAt));
    }
}
