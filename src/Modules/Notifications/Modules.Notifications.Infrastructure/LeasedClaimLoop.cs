using Modules.Tenancy.Application;

namespace Modules.Notifications.Infrastructure;

/// <summary>
/// Card 621: the claim loop shared by the processors that take their rows with a lease in SQL (push, task notice escalation, birthday
/// deliveries). The SQL of each table, its order and what is done to a row stay in each processor; what is common lives here.
///
/// <para>Deletion guard (rule "La guarda de eliminación", in tenancy-y-servicios.md): a row of a tenant with a requested deletion is left
/// untouched, before anything else, and its tenant is left out of the claim for the rest of the pass: the purger deletes those rows, and
/// being the oldest they would otherwise fill every batch and starve the other tenants. The list is not kept between passes.</para>
///
/// <para>Every lap computes its own <c>now</c> and lease end: a lap that starts minutes after the first (the first one was slow) must not
/// take rows that are born expired, or renew an ownership to a time already past, and another replica would send twice.</para>
/// </summary>
internal static class LeasedClaimLoop
{
    internal sealed class ClaimedRow
    {
        public Guid Id { get; set; }

        public Guid TenantId { get; set; }

        public void Deconstruct(out Guid id, out Guid tenantId) => (id, tenantId) = (Id, TenantId);
    }

    /// <summary>The lease end doubles as the pass's ownership token: it is truncated to the microseconds Postgres stores, so it compares.</summary>
    internal static DateTimeOffset ToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);

    /// <param name="deletionState">Asked per row, no cache.</param>
    /// <param name="batchSize">The LIMIT of the claim: a lap that came full may have more behind it.</param>
    /// <param name="firstNow">The <c>now</c> of the first lap (the tests pass their own).</param>
    /// <param name="elapsed">Time the pass has taken, read from the clock when a lap starts after the first one.</param>
    /// <param name="lease">How long a claim holds a row.</param>
    /// <param name="claim">Takes a batch with the lap's now, lease end and the tenants to leave out.</param>
    /// <param name="process">Handles one claimed row with the lap's now and lease end.</param>
    /// <param name="onRowFailed">Logs a row that threw; the row keeps its claim and the others go on.</param>
    /// <param name="afterRow">Runs after every row, even a failed one (the processors clear their change tracker).</param>
    /// <returns>How many rows the last claim took; a full batch means there may be more.</returns>
    internal static async Task<int> RunAsync(
        ITenantDeletionState deletionState,
        int batchSize,
        DateTimeOffset firstNow,
        Func<TimeSpan> elapsed,
        TimeSpan lease,
        Func<DateTimeOffset, DateTimeOffset, Guid[], CancellationToken, Task<IReadOnlyList<ClaimedRow>>> claim,
        Func<Guid, DateTimeOffset, DateTimeOffset, CancellationToken, Task> process,
        Action<Guid, Exception> onRowFailed,
        Action afterRow,
        CancellationToken cancellationToken)
    {
        var excluded = new HashSet<Guid>();
        var first = true;
        while (true)
        {
            var now = first ? firstNow : firstNow + elapsed();
            first = false;
            var leaseEnd = ToMicroseconds((now + lease).ToUniversalTime());
            var claimed = await claim(now, leaseEnd, [.. excluded], cancellationToken);
            var grew = false;
            foreach (var (id, tenantId) in claimed)
            {
                try
                {
                    if (excluded.Contains(tenantId))
                    {
                        continue;
                    }

                    // Nothing is written for the row, not even a release: it keeps its lease until the purger deletes it. This goes before
                    // the attempts check of each processor, or the row would end Failed on its fourth claim. Only «true» is acted on.
                    if (await deletionState.IsDeletionRequestedAsync(tenantId, cancellationToken))
                    {
                        grew |= excluded.Add(tenantId);
                        continue;
                    }

                    await process(id, now, leaseEnd, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    onRowFailed(id, exception);
                }
                finally
                {
                    afterRow();
                }
            }

            // A full batch with a new tenant to leave out may hide rows of the others behind it: claim again. It ends because every lap
            // needs one more tenant in the list. The count is the last claim's, which is the one that says whether there is more work.
            if (!grew || claimed.Count < batchSize)
            {
                return claimed.Count;
            }
        }
    }
}
