namespace Modules.Catalog.Application;

/// <summary>
/// La marca de un tenant al que ya se le sembró «Lista base» (spec 2026-12-22, tarjeta 596). Con la marca, el arranque no vuelve a
/// crear la lista, así que una lista que el tenant borró a propósito no revive. Lo implementa Infrastructure.
/// </summary>
public interface IBasePriceListSeedStore
{
    Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Los tenants con marca, de toda la base: evita una transacción por tenant en cada arranque.</summary>
    Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Rastrea la marca en el contexto; la guarda la unidad de trabajo, junto con la lista.</summary>
    void Add(Guid tenantId, DateTimeOffset seededAt);
}
