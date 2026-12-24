using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>Sólo lectura y sin tracking (ver <see cref="IInvoicingCallFailureRepository"/>). Todo filtra por <c>tenant_id</c>.</summary>
internal sealed class InvoicingCallFailureRepository(InvoicingDbContext dbContext) : IInvoicingCallFailureRepository
{
    public async Task<(IReadOnlyList<InvoicingCallFailure> Items, int Total)> SearchAsync(
        Guid tenantId,
        string? providerKey,
        string? operation,
        int? status,
        DateTimeOffset? since,
        DateTimeOffset? until,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = dbContext.CallFailures.AsNoTracking().Where(failure => failure.TenantId == tenantId);
        // Un filtro opcional se omite del texto cuando no viene: nunca se manda como parámetro nulo.
        if (providerKey is not null)
        {
            query = query.Where(failure => failure.ProviderKey == providerKey);
        }

        if (operation is not null)
        {
            query = query.Where(failure => failure.Operation == operation);
        }

        if (status is { } code)
        {
            query = query.Where(failure => failure.Status == code);
        }

        // Npgsql rechaza un offset distinto de cero en un parámetro timestamptz: la hora local que manda la pantalla se pasa a UTC.
        if (since?.ToUniversalTime() is { } start)
        {
            query = query.Where(failure => failure.OccurredAt >= start);
        }

        if (until?.ToUniversalTime() is { } end)
        {
            query = query.Where(failure => failure.OccurredAt <= end);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(failure => failure.OccurredAt)
            .ThenByDescending(failure => failure.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<InvoicingCallFailure?> FindAsync(Guid tenantId, Guid id, string? providerKey, CancellationToken cancellationToken)
    {
        var query = dbContext.CallFailures.AsNoTracking().Where(failure => failure.TenantId == tenantId && failure.Id == id);
        if (providerKey is not null)
        {
            query = query.Where(failure => failure.ProviderKey == providerKey);
        }

        return await query.FirstOrDefaultAsync(cancellationToken);
    }
}
